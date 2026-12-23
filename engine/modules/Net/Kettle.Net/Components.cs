using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Reflection;

namespace Kettle.Net;

/// <summary>Makes its object networked: the same object on every machine, with one owner (the host, client 0,
/// unless it was spawned for a player). A scene's own networked objects keep their saved ID as network ID; spawned
/// ones get theirs from the host. Without a session (single player) this machine is host and owner of everything.
/// It's spawned (<see cref="IsSpawned"/>; its networked behaviours get OnNetworkSpawn) before any behaviour's Start, as
/// in Unity's Netcode, and despawned when it goes away. A copy made with Instantiate waits for the host's
/// <see cref="Spawn"/> (or <see cref="SpawnAsPlayerObject"/>, <see cref="SpawnWithOwnership"/>), as in Unity.</summary>
[Order(-1000)]
[PlayOnly]   // waits for Play: stopped, the editor shows it but it doesn't act
public sealed class NetworkObject : Behaviour
{
    /// <summary>The network ID (the same on every machine).</summary>
    public ulong netId { get; internal set; }
    public int ownerClientId { get; internal set; }
    /// <summary>The prefab it was spawned from (null for a scene's own object).</summary>
    public string prefab { get; internal set; }
    /// <summary>Unity's: when its owner leaves, the host takes the object over instead of removing it (a horse whose
    /// rider left stays in the world).</summary>
    public bool DontDestroyWithOwner;

    internal NetworkSession session;
    /// <summary>The NetworkTransforms on the object and its children (not under another networked object), in
    /// hierarchy order: a pose names its transform by its place here. A player's body may be a child (Bards').</summary>
    internal readonly List<NetworkTransform> transforms = new();
    /// <summary>The first of <see cref="transforms"/> (the object's own, when it has one).</summary>
    internal NetworkTransform netTransform => transforms.Count > 0 ? transforms[0] : null;
    internal readonly List<NetworkBehaviour> behaviours = new();
    internal bool isPlayerObject, awaitingSpawn;

    public bool IsOwner => session == null || !session.IsConnected || session.LocalClientId == ownerClientId;
    public bool IsServer => session == null || !session.IsConnected || session.IsServer;
    public bool IsClient => session == null || session.IsClient;
    public bool IsHost => session == null || !session.IsConnected || session.IsHost;
    /// <summary>Spawned on the network (offline too: there this machine is the whole network).</summary>
    public bool IsSpawned { get; private set; }
    /// <summary>This machine's own player object.</summary>
    public bool IsLocalPlayer => IsOwner && (isPlayerObject || prefab != null && session != null && prefab == session.PlayerPrefab);

    // ---- Unity Netcode's names ----

    public ulong NetworkObjectId => netId;
    public ulong OwnerClientId => (ulong)ownerClientId;
    /// <summary>A player's own object (spawned with <see cref="SpawnAsPlayerObject"/>, or the session's player prefab).</summary>
    public bool IsPlayerObject => isPlayerObject;
    public bool IsOwnedByServer => ownerClientId == NetworkSession.ServerClientId;
    /// <summary>Spawned from the scene (true) or by the host (false); null until spawned.</summary>
    public bool? IsSceneObject => IsSpawned ? prefab == null : null;
    public NetworkManager NetworkManager => session?.Manager ?? NetworkManager.Singleton;

    /// <summary>Host only: puts this copy of a prefab on the network, owned by the host.</summary>
    public void Spawn(bool destroyWithScene = false) => SpawnAs(NetworkSession.ServerClientId, false);
    /// <summary>Host only: puts this copy of a prefab on the network, owned by <paramref name="clientId"/>.</summary>
    public void SpawnWithOwnership(ulong clientId, bool destroyWithScene = false) => SpawnAs((int)clientId, false);
    /// <summary>Host only: puts this copy of a prefab on the network as <paramref name="clientId"/>'s player object.</summary>
    public void SpawnAsPlayerObject(ulong clientId, bool destroyWithScene = false) => SpawnAs((int)clientId, true);

    void SpawnAs(int owner, bool player)
    {
        if (IsSpawned) { Log.Warn($"{name}: already spawned"); return; }
        if (session != null && session.IsConnected)
        {
            if (!session.IsServer) { Log.Warn($"{name}: only the host spawns networked objects"); return; }
            if (!session.SpawnExisting(this, owner, player)) return;
        }
        else { ownerClientId = owner; isPlayerObject = player; session?.Register(this); }
        awaitingSpawn = false;
        MarkSpawned();
    }

    /// <summary>Host only: takes the object off the network everywhere (and destroys it, unless told not to).</summary>
    public void Despawn(bool destroy = true)
    {
        if (!IsSpawned) return;
        if (session != null && session.IsConnected)
        {
            if (!session.IsServer) { Log.Warn($"{name}: only the host despawns networked objects"); return; }
            session.Despawn(this, destroy);
            return;
        }
        Unspawn();
        if (destroy) entity.scene?.Destroy(entity);
    }

    /// <summary>Host only: gives the object to <paramref name="newOwnerClientId"/> (its behaviours hear
    /// OnLostOwnership / OnGainedOwnership on the machines concerned, and OnOwnershipChanged everywhere).</summary>
    public void ChangeOwnership(ulong newOwnerClientId)
    {
        if (session != null && session.IsConnected)
        {
            if (!session.IsServer) { Log.Warn($"{name}: only the host changes ownership"); return; }
            session.ChangeOwner(this, (int)newOwnerClientId);
        }
        else OwnerChanged(ownerClientId, (int)newOwnerClientId, 0);
    }

    /// <summary>Host only: gives the object back to the host.</summary>
    public void RemoveOwnership() => ChangeOwnership(NetworkSession.ServerClientId);

    internal void OwnerChanged(int was, int now, int local)
    {
        ownerClientId = now;
        foreach (var t in transforms) t.OwnerChanged();
        if (was == now) return;
        foreach (var b in behaviours)
        {
            if (b.isDestroyed) continue;
            if (b is PredictedBase p) p.Reset();   // the new owner counts its steps afresh
            if (was == local) b.CallOwnership(gained: false);
            if (now == local) b.CallOwnership(gained: true);
            b.CallOwnershipChanged((ulong)was, (ulong)now);
        }
    }

    // ---- lifecycle ----

    protected override void Awake()
    {
        // every networked behaviour on the object and its children (not those under another networked object), in
        // hierarchy order: the same index on every machine
        Collect(entity);
    }

    void Collect(Entity e)
    {
        foreach (var b in e.components)
        {
            if (b is NetworkBehaviour nb) { nb.index = behaviours.Count; nb.net = this; behaviours.Add(nb); }
            else if (b is NetworkTransform nt)
            {
                // a pose names its transform in 6 bits
                if (transforms.Count == 64) { Log.Warn($"{name}: only 64 NetworkTransforms an object are synced; {nt.name}'s isn't"); continue; }
                nt.poseIndex = transforms.Count; nt.net = this; transforms.Add(nt);
            }
        }
        foreach (var child in e.children)
            if (child.GetComponent<NetworkObject>() == null) Collect(child);
    }

    protected override void OnEnable()
    {
        session = NetworkSession.Of(this);
        if (!awaitingSpawn) session?.Register(this);
    }

    protected override void Start()
    {
        if (IsSpawned || awaitingSpawn) return;
        MarkSpawned();
    }

    internal void MarkSpawned()
    {
        if (IsSpawned) return;
        IsSpawned = true;
        foreach (var b in behaviours) if (!b.isDestroyed) b.CallNetwork(spawn: true);
    }

    internal void Unspawn()
    {
        if (!IsSpawned) return;
        IsSpawned = false;
        foreach (var b in behaviours) b.CallNetwork(spawn: false);
    }

    protected override void OnDestroy()
    {
        session?.Destroyed(this);
        Unspawn();
        session?.Unregister(this);
    }

    /// <summary>A copy made with Instantiate: it remembers its prefab and waits to be spawned by the host.</summary>
    protected override void CopiedFrom(Behaviour source, IReadOnlyDictionary<Object, Object> copies)
    {
        var from = (NetworkObject)source;
        prefab = from.entity?.scene?.PrefabPath(from.entity) ?? from.prefab;
        netId = 0;
        ownerClientId = NetworkSession.ServerClientId;
        isPlayerObject = false;
        awaitingSpawn = true;
    }
}

/// <summary>Sends its object's pose from the one who moves it (the owner, or the host) to everyone else, who play it
/// back <see cref="interpolationDelay"/> behind the newest pose they have, gliding between poses, so late and lost
/// packets don't show. Poses carry the mover's clock: a late one never overrides a newer one. When the object comes to
/// rest, its last pose goes once more reliably, so everyone sees exactly where it stopped. Nothing allocates per frame.
/// Unity's ClientNetworkTransform (a game's subclass whose <see cref="OnIsServerAuthoritative"/> is false) is the
/// owner-moved kind, Kettle's default.</summary>
[PlayOnly]   // waits for Play: stopped, the editor shows it but it doesn't act
public class NetworkTransform : Behaviour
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

    internal const byte SendMoving = 1, SendRest = 2, SendTeleport = 3;

    // ---- Unity Netcode's names (its inspector settings, as converted scenes save them) ----

    public enum AuthorityModes { Server, Owner }
    public enum InterpolationTypes { Lerp, SmoothDampening }
    /// <summary>Who moves it: the host (Server) or the owner (Owner). Either this or <see cref="ownerAuthority"/>
    /// off makes it host-moved. (Kettle's default is the owner, unlike Unity's.)</summary>
    public AuthorityModes AuthorityMode = AuthorityModes.Owner;
    /// <summary>Followers glide between poses (on) or jump to each (off).</summary>
    public bool Interpolate = true;
    /// <summary>Which axes followers take from the mover; an axis off keeps the follower's own value. Rotation goes by
    /// Euler angle, as in Unity.</summary>
    public bool SyncPositionX = true, SyncPositionY = true, SyncPositionZ = true;
    public bool SyncRotAngleX = true, SyncRotAngleY = true, SyncRotAngleZ = true;
    /// <summary>Poses are sent in the parent's space (localPosition and localRotation) instead of the world's.</summary>
    public bool InLocalSpace;
    /// <summary>The mover sends a new pose once it has moved more than this (metres) or turned more than this
    /// (degrees) since the last one sent. Whatever it is, the pose it stops at is sent exactly.</summary>
    public float PositionThreshold, RotAngleThreshold;
    // accepted so converted scenes load; Kettle doesn't use them yet: it doesn't send scale, sends full-precision
    // positions, a moving pose's rotation in 32 bits and a stop's whole, and glides one way (notes/net.md,
    // "NetworkTransform's settings" and "Smaller poses, and fewer from far off")
    public bool SyncScaleX = true, SyncScaleY = true, SyncScaleZ = true;
    public float ScaleThreshold = 0.01f;
    public bool UseHalfFloatPrecision, UseQuaternionSynchronization, UseQuaternionCompression, SlerpPosition;
    public bool SwitchTransformSpaceWhenParented, TickSyncChildren, UseUnreliableDeltas;
    public bool PositionLerpSmoothing = true, RotationLerpSmoothing = true, ScaleLerpSmoothing = true, AutoOwnerAuthorityTickOffset = true;
    public bool NetworkTransformExpanded;   // Unity's inspector foldout
    public InterpolationTypes PositionInterpolationType, RotationInterpolationType, ScaleInterpolationType;
    public float PositionMaxInterpolationTime = 0.1f, RotationMaxInterpolationTime = 0.1f, ScaleMaxInterpolationTime = 0.1f;

    /// <summary>Unity's override point: false makes the owner move it (a ClientNetworkTransform).</summary>
    protected virtual bool OnIsServerAuthoritative() => !ownerAuthority || AuthorityMode == AuthorityModes.Server;
    /// <summary>Whether this machine moves it.</summary>
    public bool CanCommitToTransform => HasAuthority;
    /// <summary>Unity's: whether the host moves it.</summary>
    public bool IsServerAuthoritative() => OnIsServerAuthoritative();

    /// <summary>The mover only: puts the object somewhere new at once; followers jump there instead of gliding.</summary>
    public void Teleport(Vector3 newPosition, Quaternion newRotation, Vector3 newScale)
    {
        if (!HasAuthority) { Log.Warn($"{name}: only the one who moves it teleports it"); return; }
        transform.position = newPosition;
        transform.rotation = newRotation;
        transform.localScale = newScale;
        teleportPending = true;
        nextSend = 0;
    }

    struct Snap { public double T; public Vector3 P; public Quaternion R; }

    internal NetworkObject net;
    /// <summary>Its place among its networked object's transforms (what a pose names).</summary>
    internal int poseIndex;
    double nextSend;
    Vector3 lastSentPos, targetPos;
    Quaternion lastSentRot = Quaternion.Identity, targetRot = Quaternion.Identity;
    bool haveTarget, restSent, teleportPending, resting, holdPending;
    // the owner predicts its own movement (PredictedMovement): the host's poses don't move it here
    internal bool predicted;
    // followers: the newest poses, oldest first (a ring), and where in the mover's time we're playing
    readonly Snap[] snaps = new Snap[16];
    int first, count;
    double playAt;
    // the host: when each other player (by id) may next get a moving pose from far off (interest)
    double[] nextTo = Array.Empty<double>();

    internal ref double NextTo(int client)
    {
        if (client >= nextTo.Length) Array.Resize(ref nextTo, Math.Max(4, client + 4));
        return ref nextTo[client];
    }

    protected override void Awake() => net ??= GetComponentInParent<NetworkObject>();

    internal bool HasAuthority => net == null || (OnIsServerAuthoritative() ? net.IsServer : net.IsOwner);
    /// <summary>The client whose poses count: the owner, or the host.</summary>
    internal int Mover => net == null || OnIsServerAuthoritative() ? NetworkSession.ServerClientId : net.ownerClientId;

    /// <summary>The object changed hands: the new mover's clock starts afresh, so what was buffered goes.</summary>
    internal void OwnerChanged()
    {
        first = count = 0;
        haveTarget = restSent = resting = holdPending = false;
        nextSend = 0;
    }
    float Smoothing => Interpolate ? smoothing : 0;
    bool Interpolating => Smoothing > 0 && interpolationDelay > 0;

    /// <summary>The pose as the mover sends it: in the world, or in the parent's space.</summary>
    internal Vector3 SentPosition => InLocalSpace ? transform.localPosition : transform.position;
    internal Quaternion SentRotation => InLocalSpace ? transform.localRotation : transform.rotation;
    bool AllPosition => SyncPositionX && SyncPositionY && SyncPositionZ;
    bool AllRotation => SyncRotAngleX && SyncRotAngleY && SyncRotAngleZ;
    /// <summary>The mover's time of the newest pose received (followers).</summary>
    internal double NewestTime => count > 0 ? snaps[(first + count - 1) % snaps.Length].T : 0;

    /// <summary>Whether to send now: a pose while moving (at <see cref="sendRate"/>), and once more when at rest.</summary>
    internal byte Due(double now)
    {
        if (now < nextSend) return 0;
        var p = SentPosition;
        var r = SentRotation;
        double interval = 1.0 / Math.Max(1, sendRate);
        if (teleportPending)
        {
            teleportPending = restSent = false;
            nextSend = now + interval;
            lastSentPos = p;
            lastSentRot = r;
            return SendTeleport;
        }
        bool still = Same(p, r, lastFramePos, lastFrameRot);
        lastFramePos = p; lastFrameRot = r;
        if (nextSend > 0 && (Same(p, r, lastSentPos, lastSentRot) || still && !Beyond(p, r)))
        {
            // unmoved since the last pose sent, or come to rest within the thresholds: the exact pose once, reliably
            if (restSent) return 0;
            restSent = true;
            nextSend = now + interval;
            lastSentPos = p;
            lastSentRot = r;
            return SendRest;
        }
        if (nextSend > 0 && !Beyond(p, r)) return 0;   // moving, but not yet by a threshold
        restSent = false;
        nextSend = now + interval;
        lastSentPos = p;
        lastSentRot = r;
        return SendMoving;
    }

    Vector3 lastFramePos;
    Quaternion lastFrameRot = Quaternion.Identity;

    static bool Same(Vector3 p, Quaternion r, Vector3 p2, Quaternion r2)
        => Vector3.DistanceSquared(p, p2) < 1e-8f && MathF.Abs(Quaternion.Dot(r, r2)) > 0.999999f;

    /// <summary>Moved or turned past a threshold since the last pose sent (no thresholds: any change).</summary>
    bool Beyond(Vector3 p, Quaternion r)
    {
        if (PositionThreshold <= 0 && RotAngleThreshold <= 0) return true;
        if (Vector3.Distance(p, lastSentPos) > PositionThreshold) return true;
        float dot = Math.Min(1f, MathF.Abs(Quaternion.Dot(r, lastSentRot)));
        return 2 * MathF.Acos(dot) * (180 / MathF.PI) > RotAngleThreshold;
    }

    /// <summary>A pose from the mover, stamped with its clock. False (and ignored) when it's older than one we have.
    /// <paramref name="rest"/>: the mover has stopped there (it sends nothing more until it moves again).</summary>
    internal bool Receive(double time, Vector3 pos, Quaternion rot, bool teleport = false, bool rest = false)
    {
        if (count > 0 && time <= NewestTime) return false;
        bool fromRest = resting;
        resting = rest;
        if (!Interpolating)
        {
            snaps[0] = new Snap { T = time, P = pos, R = rot };
            first = 0; count = 1;
            targetPos = pos;
            targetRot = rot;
            if (!haveTarget || Smoothing <= 0 || teleport) Place(pos, rot);
            haveTarget = true;
            return true;
        }
        teleport |= count > 0 && Vector3.DistanceSquared(pos, snaps[(first + count - 1) % snaps.Length].P) > teleportDistance * teleportDistance;
        if (count == 0 || teleport)
        {
            first = 0; count = 0;
            playAt = time - interpolationDelay;
            Place(pos, rot);
        }
        // moving again after a rest: it stood still until it set off, so the playback holds there rather than gliding
        // across the whole idle time (or jumping on as if after a stall). Set off: a send interval before this pose for
        // now; when the next pose gives the speed, back from this pose by the distance it had already come
        bool refine = holdPending;
        holdPending = false;
        if (fromRest && !teleport && count > 0 && time - 1.0 / Math.Max(1, sendRate) > NewestTime)
        {
            var still = snaps[(first + count - 1) % snaps.Length];
            double holdAt = time - 1.0 / Math.Max(1, sendRate);
            Add(new Snap { T = holdAt, P = still.P, R = still.R });
            holdPending = !rest;   // a stop gives no speed to wait for: it glides there at the guess
            // playback waited at the rest; the idle time since is no use to glide through (it stood still), so skip it
            // now, up to the hold: catching up later would jump it part way along the path it has set off on
            playAt = Math.Max(playAt, Math.Min(time - interpolationDelay, holdAt));
        }
        else if (refine && !teleport && !rest && count >= 3)
        {
            int n = snaps.Length;
            ref var hold = ref snaps[(first + count - 2) % n];
            var a = snaps[(first + count - 1) % n];
            double before = snaps[(first + count - 3) % n].T, speed = Vector3.Distance(pos, a.P) / (time - a.T);
            if (speed > 1e-4)
            {
                double setOff = a.T - Vector3.Distance(a.P, hold.P) / speed;
                if (setOff < hold.T)
                {
                    double was = hold.T, now = Math.Max(setOff, before + (hold.T - before) * 0.001);
                    // already played past the new set-off: keep the copy where it is (still at the hold, or part way to
                    // a), retiming the playback rather than jumping it on; it catches up at the usual pace
                    if (playAt > now)
                    {
                        double f = Math.Clamp((playAt - was) / Math.Max(1e-6, a.T - was), 0, 1);
                        playAt = now + f * (a.T - now);
                    }
                    hold.T = now;
                }
            }
        }
        Add(new Snap { T = time, P = pos, R = rot });
        haveTarget = true;
        return true;
    }

    void Add(Snap s)
    {
        if (count == snaps.Length) { first = (first + 1) % snaps.Length; count--; }
        snaps[(first + count) % snaps.Length] = s;
        count++;
    }

    // in Update, as Unity Netcode does: scripts' LateUpdates see this frame's pose, and it comes after the physics step
    // (a follower's own Rigidbody, which still simulates, may have been pushed: by Update it is back where the mover is)
    protected override void Update()
    {
        if (!haveTarget || HasAuthority || predicted || Smoothing <= 0) return;
        if (!Interpolating)
        {
            float t = 1 - MathF.Exp(-Smoothing * Time.deltaTime);
            var p = Vector3.Lerp(HerePosition, targetPos, t);
            // close enough: land exactly (the last pose of a stopped player)
            Place(Vector3.DistanceSquared(p, targetPos) < 1e-6f ? targetPos : p, Quaternion.Slerp(HereRotation, targetRot, t));
            return;
        }
        // play interpolationDelay behind the newest pose: a little faster when behind, slower when ahead, a jump when
        // far behind (after a stall); never past the newest (it waits there: a stopped mover stays exactly put)
        double newest = NewestTime, want = newest - interpolationDelay, behind = want - playAt;
        if (behind > 3 * interpolationDelay + 0.1) playAt = want;
        else playAt += Time.deltaTime * (1 + Math.Clamp(behind * 2, -0.2, 0.2));
        if (playAt > newest) playAt = newest;
        // set off from rest, but when is still a guess (the next pose gives the speed): wait at the hold rather than
        // play the guess, which is too fast when the poses on the move before it were lost
        if (holdPending && count >= 2) playAt = Math.Min(playAt, snaps[(first + count - 2) % snaps.Length].T);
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

    Vector3 HerePosition => InLocalSpace ? transform.localPosition : transform.position;
    Quaternion HereRotation => InLocalSpace ? transform.localRotation : transform.rotation;

    /// <summary>Puts the object at a pose from the mover, on the synced axes only.</summary>
    void Place(Vector3 p, Quaternion r)
    {
        if (!AllPosition)
        {
            var here = HerePosition;
            if (!SyncPositionX) p.X = here.X;
            if (!SyncPositionY) p.Y = here.Y;
            if (!SyncPositionZ) p.Z = here.Z;
        }
        if (!AllRotation)
        {
            Vector3 want = Euler.FromQuaternion(r), here = Euler.FromQuaternion(HereRotation);
            if (!SyncRotAngleX) want.X = here.X;
            if (!SyncRotAngleY) want.Y = here.Y;
            if (!SyncRotAngleZ) want.Z = here.Z;
            r = Euler.ToQuaternion(want);
        }
        if (InLocalSpace) { transform.localPosition = p; transform.localRotation = r; }
        else { transform.position = p; transform.rotation = r; }
    }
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
/// Without a session both run at once on this machine. Unity Netcode's <c>[Rpc(SendTo.…)]</c> methods work too
/// (see <see cref="RpcAttribute"/>).
/// </summary>
public abstract partial class NetworkBehaviour : Behaviour
{
    internal int index;
    readonly List<NetworkVariableBase> found = new();
    /// <summary>The behaviour's network variables, found on first use (after every Awake: a script may make them there).</summary>
    internal List<NetworkVariableBase> variables { get { if (!variablesFound) FindVariables(); return found; } }
    internal bool anyDirty;
    internal NetworkObject net;
    Dictionary<string, MethodInfo> handlers;

    /// <summary>Its object's NetworkObject (on it, or on the nearest parent that has one).</summary>
    public NetworkObject NetworkObject => net ??= GetComponent<NetworkObject>() ?? GetComponentInParent<NetworkObject>();
    public bool HasNetworkObject => NetworkObject != null;
    public bool IsOwner => NetworkObject?.IsOwner ?? true;
    public bool IsServer => NetworkObject?.IsServer ?? true;
    public bool IsClient => NetworkObject?.IsClient ?? true;
    public bool IsHost => NetworkObject?.IsHost ?? true;
    public bool IsSpawned => NetworkObject?.IsSpawned ?? false;
    public bool IsLocalPlayer => NetworkObject?.IsLocalPlayer ?? false;
    public bool IsOwnedByServer => NetworkObject?.IsOwnedByServer ?? true;
    public ulong OwnerClientId => (ulong)(NetworkObject?.ownerClientId ?? 0);
    public ulong NetworkObjectId => NetworkObject?.netId ?? 0;
    /// <summary>The session's Unity-style manager (this runtime's).</summary>
    public NetworkManager NetworkManager => NetworkObject?.NetworkManager ?? NetworkManager.Singleton;
    /// <summary>Its index among its object's networked behaviours.</summary>
    public ushort NetworkBehaviourId => (ushort)index;

    bool variablesFound;

    /// <summary>Finds the variables (by field name, so every machine numbers them alike), once: as the object goes on
    /// the network (after every Awake, before OnNetworkSpawn), or at first use. Not in Awake: a script's own Awake
    /// needn't call base.Awake() (Unity's doesn't; Bards' PlayerOutfitSync doesn't), and may make its variables
    /// there (a NetworkList).</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "a game's scripts are kept whole in the player (TrimmerRootAssembly), so their fields and methods are there")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "a game's scripts are kept whole in the player (TrimmerRootAssembly), so their fields and methods are there")]
    internal void FindVariables()
    {
        if (variablesFound) return;
        variablesFound = true;
        var fields = GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(f => typeof(NetworkVariableBase).IsAssignableFrom(f.FieldType)).OrderBy(f => f.Name, StringComparer.Ordinal);
        foreach (var f in fields)
        {
            if (f.GetValue(this) is not NetworkVariableBase v)
            {
                // still null: made here if it can be (a generic one's constructor may not be in an ahead-of-time player)
                try { v = (NetworkVariableBase)Activator.CreateInstance(f.FieldType)!; }
                catch (Exception e) when (e is MissingMethodException or NotSupportedException or MemberAccessException)
                {
                    Log.Warn($"net: {GetType().Name}.{f.Name} is still null as its object goes on the network; not synced");
                    continue;
                }
                f.SetValue(this, v);
            }
            v.owner = this;
            v.name = f.Name;
            found.Add(v);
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
        if (spawn) FindVariables();   // before the script writes them (Bards' outfit, as it spawns)
        try { if (spawn) OnNetworkSpawn(); else OnNetworkDespawn(); }
        catch (Exception e) { Log.Error($"{GetType().Name}.{(spawn ? nameof(OnNetworkSpawn) : nameof(OnNetworkDespawn))} threw: {e.Message}"); }
    }

    /// <summary>Unity Netcode's: this machine now owns the object.</summary>
    public virtual void OnGainedOwnership() { }
    /// <summary>Unity Netcode's: this machine no longer owns the object.</summary>
    public virtual void OnLostOwnership() { }
    /// <summary>Unity Netcode's: the object changed hands (on every machine).</summary>
    protected virtual void OnOwnershipChanged(ulong previous, ulong current) { }

    internal void CallOwnership(bool gained)
    {
        try { if (gained) OnGainedOwnership(); else OnLostOwnership(); }
        catch (Exception e) { Log.Error($"{GetType().Name}.{(gained ? nameof(OnGainedOwnership) : nameof(OnLostOwnership))} threw: {e.Message}"); }
    }

    internal void CallOwnershipChanged(ulong was, ulong now)
    {
        try { OnOwnershipChanged(was, now); }
        catch (Exception e) { Log.Error($"{GetType().Name}.{nameof(OnOwnershipChanged)} threw: {e.Message}"); }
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
        if (string.IsNullOrEmpty(name)) return null;   // (a name comes from the other machine)
        if (handlers.TryGetValue(name, out var m)) return m;
        foreach (var x in GetType().GetMember(name, MemberTypes.Method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            if (x is MethodInfo { ContainsGenericParameters: false } candidate && Fits(candidate.GetParameters())) return handlers[name] = candidate;
        return null;

        static bool Fits(ParameterInfo[] ps) => ps.Length == 0
            || ps[0].ParameterType == typeof(NetReader) && (ps.Length == 1 || ps.Length == 2 && ps[1].ParameterType == typeof(int));
    }

    internal bool RequireOwnership(string name) => Handler(name)?.GetCustomAttribute<AnyoneMayCallAttribute>() == null;

    internal void Invoke(string name, NetReader args, int sender)
    {
        // the handler may write variables: they must know this behaviour first, or the write isn't sent. A host waiting
        // for players runs no frames, so an object that has just come on may not have had its spawn callbacks yet
        FindVariables();
        var m = Handler(name);
        if (m == null) { Log.Warn($"{GetType().Name}: no RPC method {name}"); return; }
        var ps = m.GetParameters();
        try
        {
            m.Invoke(this, ps.Length switch { 0 => null, 1 => new object[] { args }, _ => new object[] { args, sender } });
        }
        catch (TargetInvocationException e) { Log.Error($"{GetType().Name}.{name} threw: {e.InnerException?.Message}"); }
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
    /// <summary>What changed since the last send (a list's edits); a plain variable sends its whole value.</summary>
    internal virtual void WriteDelta(NetWriter w) => Write(w);
    /// <summary>Applies another machine's changes; <paramref name="pass"/>: the host keeps them to pass on.</summary>
    internal virtual void ReadDelta(NetReader r, bool pass) => Read(r);
    /// <summary>The changes went out.</summary>
    internal virtual void Sent() { }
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
        runtime.Types.Register<NetworkManagerBehaviour>();
        return runtime.Add(new NetworkSession(runtime));
    }
}
