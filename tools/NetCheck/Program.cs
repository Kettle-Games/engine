// NetCheck: host + client in two processes over LiteNetLib on localhost.
//   dotnet run --project tools/NetCheck              host; launches the client itself; exit 0 = both passed
//   NetCheck --role client --code <room code>        the client half
// Covers: room codes (Unity.Services stand-ins), approval + scene synchronization, a networked scene load with an
// in-scene NetworkObject, prefab spawning as player objects, NetworkVariable (server- and owner-written),
// NetworkList, RPCs both ways (SendTo.Server / NotMe / ClientsAndHost / Owner, unmanaged, FixedString and
// INetworkSerializable arguments), owner-authoritative NetworkTransform, ownership change, despawn, shutdown.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Kettle.Compat;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Components;
using Unity.Netcode.Transports.UTP;
using Unity.Services.Multiplayer;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

public struct Blob : INetworkSerializable
{
    public ushort Seq;
    public uint Stamp;
    public byte[] Data;
    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Seq);
        serializer.SerializeValue(ref Stamp);
        serializer.SerializeValue(ref Data);
    }
}

public class Pawn : NetworkBehaviour
{
    public readonly NetworkVariable<FixedString64Bytes> DisplayName = new NetworkVariable<FixedString64Bytes>();
    public readonly NetworkVariable<int> Score = new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    public NetworkList<FixedString128Bytes> Lines;

    public int SpawnCalls, DespawnCalls, GainedOwnership, LostOwnership;
    public int PingsReceived, PongsReceived, ShoutsReceived, BlobsReceived, OwnerPokes;
    public ulong LastPingSender;
    public string LastShout;
    public Blob LastBlob;
    public int ScoreChanges;

    void Awake() => Lines = new NetworkList<FixedString128Bytes>(null, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    public override void OnNetworkSpawn() { SpawnCalls++; Score.OnValueChanged += (a, b) => ScoreChanges++; }
    public override void OnNetworkDespawn() => DespawnCalls++;
    public override void OnGainedOwnership() => GainedOwnership++;
    public override void OnLostOwnership() => LostOwnership++;

    [Rpc(SendTo.Server)]
    public void PingRpc(int value, RpcParams rpcParams = default)
    {
        PingsReceived++;
        LastPingSender = rpcParams.Receive.SenderClientId;
        PongRpc(value + 1);
    }

    [Rpc(SendTo.ClientsAndHost)]
    void PongRpc(int value) { if (value == 42) PongsReceived++; }

    [Rpc(SendTo.NotMe, Delivery = RpcDelivery.Unreliable, RequireOwnership = true)]
    public void ShoutRpc(byte a, short b, FixedString32Bytes text)
    {
        if (IsOwner) return;
        ShoutsReceived++;
        LastShout = $"{a}/{b}/{text}";
    }

    [Rpc(SendTo.NotMe)]
    public void BlobRpc(Blob blob) { BlobsReceived++; LastBlob = blob; }

    [Rpc(SendTo.Owner, RequireOwnership = false)]
    public void PokeOwnerRpc() => OwnerPokes++;
}

/// <summary>Like Bards' ClientNetworkTransform.</summary>
public class OwnerTransform : NetworkTransform
{
    protected override bool OnIsServerAuthoritative() => false;
}

public class SceneCounter : NetworkBehaviour
{
    public readonly NetworkVariable<int> Count = new NetworkVariable<int>(0);
    public int Spawned;
    public override void OnNetworkSpawn() => Spawned++;
}

static class P
{
    const uint PawnHash = 2001, CounterHash = 1001;
    static int checks, fails;
    static string role = "host";
    static GameObject pawnPrefab;
    static NetworkManager nm;
    static readonly Stopwatch clock = Stopwatch.StartNew();

    static void Ok(bool c, string what)
    {
        checks++;
        Console.WriteLine($"[{role}] {(c ? "ok  " : "FAIL")} {what}");
        if (!c) fails++;
    }

    static int Main(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--role") role = args[i + 1];
        }
        string code = null;
        for (int i = 0; i < args.Length - 1; i++) if (args[i] == "--code") code = args[i + 1];

        Kettle.Log.Echo = false;
        Kettle.Log.Logged += (level, msg) =>
        {
            if (msg.Contains("[Netcode]") || msg.Contains("[Services]") || level != Kettle.LogLevel.Info) Console.WriteLine($"[{role}] log {level}: {msg}");
        };

        SceneManager.Loader = BuildScene;
        NetSystems.Init();
        NetSystems.PrefabResolver = h => h == PawnHash ? pawnPrefab : null;
        pawnPrefab = MakePawnPrefab();
        SceneManager.LoadNow("Assets/Lobby.unity", LoadSceneMode.Single);

        var go = new GameObject("NetworkManager");
        var transport = go.AddComponent<UnityTransport>();
        nm = go.AddComponent<NetworkManager>();
        nm.NetworkConfig.NetworkTransport = transport;
        nm.NetworkConfig.TickRate = 30;

        try { return role == "client" ? Client(code) : Host(); }
        catch (Exception e) { Console.WriteLine($"[{role}] FAIL exception: {e}"); return 1; }
        finally { if (nm != null && nm.IsListening) { nm.Shutdown(); Pump(0.2); } }
    }

    static GameObject MakePawnPrefab()
    {
        var p = NetSystems.NewPrefabAsset("Pawn");
        var no = p.AddComponent<NetworkObject>();
        NetSystems.SetGlobalObjectIdHash(no, PawnHash);
        p.AddComponent<Pawn>();
        var nt = p.AddComponent<OwnerTransform>();
        nt.PositionThreshold = 0.001f;
        return p;
    }

    static List<GameObject> BuildScene(string path, SceneRegistry.SceneData data)
    {
        var roots = new List<GameObject>();
        if (path.EndsWith("Arena.unity"))
        {
            var counter = new GameObject("Counter");
            var no = counter.AddComponent<NetworkObject>();
            NetSystems.SetGlobalObjectIdHash(no, CounterHash);
            counter.AddComponent<SceneCounter>();
            roots.Add(counter);
        }
        var marker = new GameObject(System.IO.Path.GetFileNameWithoutExtension(path) + " marker");
        roots.Add(marker);
        return roots;
    }

    // ---- frame pump ----

    static void Frame()
    {
        PlayerLoop.Frame(1f / 60f);
        Thread.Sleep(5);
    }

    static void Pump(double seconds)
    {
        double until = clock.Elapsed.TotalSeconds + seconds;
        while (clock.Elapsed.TotalSeconds < until) Frame();
    }

    static bool WaitFor(Func<bool> cond, string what, double timeout = 10)
    {
        double until = clock.Elapsed.TotalSeconds + timeout;
        while (clock.Elapsed.TotalSeconds < until)
        {
            Frame();
            if (cond()) { Ok(true, what); return true; }
        }
        Ok(false, what + " (timed out)");
        return false;
    }

    static T Find<T>(Func<T, bool> pick) where T : Object
    {
        foreach (var o in Object.FindObjectsByType<T>(FindObjectsSortMode.None)) if (pick(o)) return o;
        return null;
    }

    // =========================================================================================== offline
    // Bards' "Play Offline" never starts Netcode: player prefabs are instantiated unspawned and every sync script
    // takes its !IsSpawned path. Nothing may throw, log errors or send, and local state must just work.
    static void Offline()
    {
        int errors = 0;
        Action<Kettle.LogLevel, string> count = (l, m) => { if (l == Kettle.LogLevel.Error) errors++; };
        Kettle.Log.Logged += count;
        var go = Object.Instantiate(pawnPrefab, new Vector3(2, 0, 3), Quaternion.identity);
        var pawn = go.GetComponent<Pawn>();
        var no = go.GetComponent<NetworkObject>();
        Pump(0.1);
        Ok(!pawn.IsSpawned && !pawn.IsOwner && !pawn.IsServer && !pawn.IsClient && pawn.OwnerClientId == 0 && no.NetworkObjectId == 0, "offline: unspawned flags");
        Ok(pawn.NetworkObject == no && pawn.NetworkManager == nm && !nm.IsListening, "offline: NetworkObject / NetworkManager references");
        int changes = 0;
        pawn.DisplayName.OnValueChanged += (a, b) => changes++;
        pawn.DisplayName.Value = new FixedString64Bytes("solo");
        pawn.Score.Value = 3;
        Ok(pawn.DisplayName.Value.ToString() == "solo" && pawn.Score.Value == 3 && changes == 1, "offline: NetworkVariable writes are local");
        int listEvents = 0;
        pawn.Lines.OnListChanged += e => listEvents++;
        pawn.Lines.Add(new FixedString128Bytes("a"));
        pawn.Lines.Add(new FixedString128Bytes("b"));
        pawn.Lines[0] = new FixedString128Bytes("c");
        pawn.Lines.RemoveAt(1);
        Ok(pawn.Lines.Count == 1 && pawn.Lines[0].ToString() == "c" && listEvents == 4, "offline: NetworkList works locally");
        pawn.Lines.Clear();
        Ok(pawn.Lines.Count == 0, "offline: NetworkList.Clear");
        go.transform.position = new Vector3(7, 0, 7);
        Pump(0.1);
        Ok(go.transform.position == new Vector3(7, 0, 7), "offline: NetworkTransform leaves the transform alone");
        Ok(nm.ServerTime.Time == 0 && nm.SpawnManager.SpawnedObjects.Count == 0, "offline: no time, nothing spawned");
        Object.Destroy(go);
        Pump(0.05);
        Kettle.Log.Logged -= count;
        Ok(errors == 0, "offline: no errors logged (" + errors + ")");
    }

    // A join to a room nobody hosts must fail cleanly: the task faults with SessionException (what Bards' menu
    // catches) and the manager stops, ready for the next attempt.
    static void FailedJoin()
    {
        var transport = (UnityTransport)nm.NetworkConfig.NetworkTransport;
        var field = typeof(UnityTransport).GetField("m_MaxConnectAttempts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        int saved = (int)field.GetValue(transport);
        field.SetValue(transport, 5);
        bool stopped = false;
        Action<bool> onStopped = _ => stopped = true;
        nm.OnClientStopped += onStopped;
        var join = MultiplayerService.Instance.JoinSessionByCodeAsync("127.0.0.1:7790");
        WaitFor(() => join.IsCompleted && stopped, "join to an empty address finishes", 15);
        Ok(join.IsFaulted && join.Exception.InnerException is SessionException, "it fails with SessionException: " + join.Exception?.InnerException?.Message);
        Ok(!nm.IsListening && !nm.ShutdownInProgress, "manager stopped after the failed join");
        nm.OnClientStopped -= onStopped;
        field.SetValue(transport, saved);
        // the stand-in services leave the old "port" on the transport; the host uses its configured one
        transport.SetConnectionData("127.0.0.1", 7777);
    }

    // =========================================================================================== host

    static int Host()
    {
        Offline();
        FailedJoin();
        NetSystems.HostListenAddress = "127.0.0.1";   // this machine only: no firewall prompt
        var task = MultiplayerService.Instance.CreateSessionAsync(new SessionOptions { MaxPlayers = 4 }.WithRelayNetwork());
        Ok(task.IsCompletedSuccessfully && nm.IsHost && nm.IsListening, "CreateSessionAsync starts a host");
        string code = task.Result.Code;
        Ok(!string.IsNullOrEmpty(code), "session has a room code: " + code);

        // client half: same executable
        var exe = Environment.ProcessPath;
        var dll = typeof(P).Assembly.Location;
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        if (System.IO.Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) psi.ArgumentList.Add(dll);
        psi.ArgumentList.Add("--role"); psi.ArgumentList.Add("client");
        psi.ArgumentList.Add("--code"); psi.ArgumentList.Add(code);
        using var child = Process.Start(psi);

        ulong clientId = 0;
        nm.OnClientConnectedCallback += id => { if (id != NetworkManager.ServerClientId) clientId = id; };
        int disconnects = 0;
        nm.OnClientDisconnectCallback += id => { if (id != NetworkManager.ServerClientId) disconnects++; };
        bool synced = false;
        SceneEvent loadCompleted = null;
        nm.SceneManager.OnSceneEvent += e =>
        {
            if (e.SceneEventType == SceneEventType.SynchronizeComplete && e.ClientId != NetworkManager.ServerClientId) synced = true;
            if (e.SceneEventType == SceneEventType.LoadEventCompleted) loadCompleted = e;
        };

        if (!WaitFor(() => clientId != 0 && synced, "client connected and synchronized", 15)) return Finish(child);
        Ok(nm.ConnectedClientsIds.Count == 2, "two connected clients (host + 1)");

        // networked scene load
        var status = nm.SceneManager.LoadScene("Arena", LoadSceneMode.Single);
        Ok(status == SceneEventProgressStatus.Started, "LoadScene started");
        if (!WaitFor(() => loadCompleted != null, "LoadEventCompleted", 15)) return Finish(child);
        Ok(loadCompleted.ClientsThatCompleted.Contains(clientId) && loadCompleted.ClientsThatCompleted.Contains(0), "both completed the load");
        Ok(SceneManager.GetActiveScene().name == "Arena", "host is in Arena");
        var counter = Find<SceneCounter>(_ => true);
        Ok(counter != null && counter.IsSpawned && counter.Spawned == 1, "in-scene object spawned on host");

        // players
        var hostPawn = Object.Instantiate(pawnPrefab, new Vector3(1, 0, 0), Quaternion.identity).GetComponent<NetworkObject>();
        hostPawn.SpawnAsPlayerObject(NetworkManager.ServerClientId);
        var clientPawn = Object.Instantiate(pawnPrefab, new Vector3(-1, 0, 0), Quaternion.identity).GetComponent<NetworkObject>();
        clientPawn.SpawnAsPlayerObject(clientId);
        var hp = hostPawn.GetComponent<Pawn>();
        var cp = clientPawn.GetComponent<Pawn>();
        Ok(hp.IsOwner && !cp.IsOwner && cp.OwnerClientId == clientId, "ownership on host");
        Ok(nm.ConnectedClients[clientId].PlayerObject == clientPawn, "ConnectedClients[c].PlayerObject");

        hp.DisplayName.Value = new FixedString64Bytes("host pawn");
        hp.Lines.Add(new FixedString128Bytes("one"));
        hp.Lines.Add(new FixedString128Bytes("two"));
        counter.Count.Value = 42;

        // client drives the rest; host reacts
        WaitFor(() => cp.Score.Value == 7, "owner-written NetworkVariable from client", 10);
        Ok(cp.ScoreChanges >= 1, "OnValueChanged fired on host");
        WaitFor(() => cp.PingsReceived == 1, "client → server RPC (SendTo.Server)", 10);
        Ok(cp.LastPingSender == clientId, "RpcParams.Receive.SenderClientId");
        WaitFor(() => cp.ShoutsReceived >= 1, "client → others RPC (NotMe, unreliable, FixedString)", 10);
        Ok(cp.LastShout == "3/-1234/from client", "shout arguments: " + cp.LastShout);
        WaitFor(() => Vector3.Distance(clientPawn.transform.position, new Vector3(-4, 0, 2)) < 0.01f, "owner-authoritative NetworkTransform moves on host", 10);

        // host → client
        hp.ShoutRpc(9, 4321, new FixedString32Bytes("from host"));
        hp.BlobRpc(new Blob { Seq = 77, Stamp = 123456, Data = new byte[] { 1, 2, 3, 250 } });
        hostPawn.transform.position = new Vector3(5, 0, 0);
        WaitFor(() => hp.OwnerPokes == 1, "client pokes the host-owned pawn (SendTo.Owner)", 10);
        Ok(cp.OwnerPokes == 0, "SendTo.Owner did not run on the other pawn");

        // ownership change and despawn
        Pump(0.5);
        hostPawn.ChangeOwnership(clientId);
        Ok(hp.LostOwnership == 1 && hostPawn.OwnerClientId == clientId, "host lost ownership");
        Pump(0.5);
        hostPawn.Despawn(true);
        Ok(hp.DespawnCalls == 1, "OnNetworkDespawn on host");

        // the client finishes by disconnecting; its exit code is its verdict
        WaitFor(() => disconnects == 1, "client disconnected", 20);
        Ok(!nm.ConnectedClients.ContainsKey(clientId) && !clientPawn, "client's player object destroyed with its owner");
        return Finish(child);
    }

    static int Finish(Process child)
    {
        if (!child.WaitForExit(15000)) { child.Kill(); Ok(false, "client exited"); }
        else Ok(child.ExitCode == 0, "client passed (exit code " + child.ExitCode + ")");
        nm.Shutdown();
        bool stopped = false;
        nm.OnServerStopped += _ => stopped = true;
        Pump(0.2);
        Ok(stopped && !nm.IsListening, "host shut down");
        Console.WriteLine($"[{role}] {checks - fails}/{checks} checks passed");
        return fails == 0 ? 0 : 1;
    }

    // =========================================================================================== client

    static int Client(string code)
    {
        bool sawSyncComplete = false;
        string loadedScene = null;
        var join = MultiplayerService.Instance.JoinSessionByCodeAsync(code);
        nm.SceneManager.OnSceneEvent += e =>
        {
            if (e.SceneEventType == SceneEventType.SynchronizeComplete) sawSyncComplete = true;
            if (e.SceneEventType == SceneEventType.LoadComplete) loadedScene = e.SceneName;
        };
        if (!WaitFor(() => join.IsCompleted, "JoinSessionByCodeAsync completes", 15)) return Done();
        Ok(join.IsCompletedSuccessfully && nm.IsConnectedClient && !nm.IsServer, "joined as client " + nm.LocalClientId);
        Ok(sawSyncComplete, "SynchronizeComplete raised on the client");

        if (!WaitFor(() => SceneManager.GetActiveScene().name == "Arena", "client followed the host to Arena", 15)) return Done();
        Ok(loadedScene == "Arena", "LoadComplete for Arena");

        Pawn mine = null, theirs = null;
        WaitFor(() =>
        {
            mine = Find<Pawn>(p => p.IsSpawned && p.IsOwner);
            theirs = Find<Pawn>(p => p.IsSpawned && !p.IsOwner);
            return mine != null && theirs != null;
        }, "both player objects spawned on the client", 10);
        if (mine == null || theirs == null) return Done();
        Ok(mine.SpawnCalls == 1 && mine.NetworkObject.IsPlayerObject && mine.NetworkObject.IsLocalPlayer, "own pawn is the local player");
        Ok(nm.LocalClient.PlayerObject == mine.NetworkObject, "LocalClient.PlayerObject");
        Ok(Vector3.Distance(mine.transform.position, new Vector3(-1, 0, 0)) < 0.001f, "spawn position");

        var counter = Find<SceneCounter>(_ => true);
        Ok(counter != null && counter.IsSpawned && counter.Spawned == 1 && counter.NetworkObject.IsSceneObject == true, "in-scene object matched and spawned");
        WaitFor(() => counter.Count.Value == 42, "server-written NetworkVariable on in-scene object", 10);
        WaitFor(() => theirs.DisplayName.Value.ToString() == "host pawn", "FixedString NetworkVariable", 10);
        WaitFor(() => theirs.Lines.Count == 2 && theirs.Lines[1].ToString() == "two", "NetworkList", 10);

        // client → host
        mine.Score.Value = 7;
        mine.PingRpc(41);
        mine.ShoutRpc(3, -1234, new FixedString32Bytes("from client"));
        mine.transform.position = new Vector3(-4, 0, 2);
        WaitFor(() => mine.PongsReceived == 1, "server → clients RPC reply (ClientsAndHost)", 10);

        // host → client
        WaitFor(() => theirs.ShoutsReceived == 1, "host → client RPC (NotMe)", 10);
        Ok(theirs.LastShout == "9/4321/from host", "shout arguments: " + theirs.LastShout);
        WaitFor(() => theirs.BlobsReceived == 1, "INetworkSerializable RPC argument", 10);
        Ok(theirs.LastBlob.Seq == 77 && theirs.LastBlob.Stamp == 123456 && theirs.LastBlob.Data != null && theirs.LastBlob.Data.Length == 4 && theirs.LastBlob.Data[3] == 250, "blob contents");
        WaitFor(() => Vector3.Distance(theirs.transform.position, new Vector3(5, 0, 0)) < 0.01f, "remote NetworkTransform interpolates to the host's pose", 10);
        theirs.PokeOwnerRpc();

        // ownership change, then despawn of the host's pawn
        var theirObject = theirs.NetworkObject;
        WaitFor(() => theirs.GainedOwnership == 1 && theirs.IsOwner, "gained ownership (OnGainedOwnership)", 10);
        WaitFor(() => !theirObject, "despawned object destroyed on the client", 10);
        Ok(theirs.DespawnCalls == 1, "OnNetworkDespawn on client");

        // leave
        bool stopped = false;
        nm.OnClientStopped += wasHost => stopped = !wasHost;
        nm.Shutdown();
        WaitFor(() => stopped && !nm.IsListening, "client shut down (OnClientStopped)", 5);
        Ok(!mine, "own pawn destroyed on shutdown");
        return Done();
    }

    static int Done()
    {
        Console.WriteLine($"[{role}] {checks - fails}/{checks} checks passed");
        return fails == 0 ? 0 : 1;
    }
}
