// NetCheck: host + client in two processes over LiteNetLib on localhost.
//   dotnet run --project tools/NetCheck              host; launches the client itself; exit 0 = both passed
//   NetCheck --role client --code <room code>        the client half
//   dotnet run --project tools/NetCheck -- --multi  host + peers A, B, C: three players, relays between clients,
//                                                   a clean leave and rejoin, a killed peer timed out, a late join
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
        string code = null, name = null;
        bool multi = false;
        for (int i = 0; i < args.Length - 1; i++) if (args[i] == "--code") code = args[i + 1];
        for (int i = 0; i < args.Length - 1; i++) if (args[i] == "--name") name = args[i + 1];
        foreach (var a in args) if (a == "--multi") multi = true;
        if (role == "peer") role = "peer " + name;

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

        try { return role == "client" ? Client(code) : role.StartsWith("peer") ? Peer(name, code) : multi ? Multi() : Host(); }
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

    // =========================================================================================== multi
    // --multi: a host and three more processes. Peers A and B join; everything flows between them through the host
    // (owner-written variables, NotMe / ClientsAndHost RPCs, owner-authoritative transforms). A leaves cleanly and
    // joins again in the same process (a new client id); B is killed and must be timed out; C joins late and must get
    // the current state in its synchronization snapshot. Players and owned objects of the leavers go everywhere.

    static readonly System.Reflection.FieldInfo DisconnectTimeoutField =
        typeof(UnityTransport).GetField("m_DisconnectTimeoutMS", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

    static Process StartPeer(string name, string code)
    {
        var exe = Environment.ProcessPath;
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        if (System.IO.Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) psi.ArgumentList.Add(typeof(P).Assembly.Location);
        psi.ArgumentList.Add("--role"); psi.ArgumentList.Add("peer");
        psi.ArgumentList.Add("--name"); psi.ArgumentList.Add(name);
        psi.ArgumentList.Add("--code"); psi.ArgumentList.Add(code);
        return Process.Start(psi);
    }

    static List<Pawn> Players()
    {
        var list = new List<Pawn>();
        foreach (var p in Object.FindObjectsByType<Pawn>(FindObjectsSortMode.None))
            if (p.IsSpawned && p.NetworkObject.IsPlayerObject) list.Add(p);
        list.Sort((a, b) => a.OwnerClientId.CompareTo(b.OwnerClientId));
        return list;
    }

    static Pawn MyPawn() => Players().Find(p => p.IsOwner);
    static Pawn PlayerOf(ulong id) => Players().Find(p => p.OwnerClientId == id);
    static Pawn PropOf(ulong id) => Find<Pawn>(p => p.IsSpawned && !p.NetworkObject.IsPlayerObject && p.OwnerClientId == id);
    static bool Near(Transform t, Vector3 v) => t && Vector3.Distance(t.position, v) < 0.01f;

    // LAN room codes (what Create Room shows when it listens on every interface): short for 192.168.x.y on the default
    // port, longer otherwise; typed codes tolerate spaces, lower case and the confusable letters.
    static void RoomCodes()
    {
        void RoundTrip(string ip, int port, int length)
        {
            string code = Kettle.Net.RoomCode.Encode(System.Net.IPAddress.Parse(ip), port);
            bool ok = Kettle.Net.RoomCode.TryDecode(code, out var a, out var p) && a == ip && p == port && code.Length == length;
            Ok(ok, $"room code {ip}:{port} -> {code} ({code.Length} characters) -> {a}:{p}");
            string typed = code.Length > 3 ? code.Substring(0, 3).ToLowerInvariant() + " " + code.Substring(3).Replace('0', 'O').Replace('1', 'I') : code;
            Ok(Kettle.Net.RoomCode.TryDecode(typed, out a, out p) && a == ip && p == port, $"typed as \"{typed}\"");
        }
        RoundTrip("192.168.1.23", 7777, 6);
        RoundTrip("10.0.0.5", 7777, 7);
        RoundTrip("127.0.0.1", 7791, 10);
        Ok(Kettle.Net.RoomCode.TryDecode("127.0.0.1:7791", out var addr, out var port) && addr == "127.0.0.1" && port == 7791, "a plain address:port is a code too");
        Ok(!Kettle.Net.RoomCode.TryDecode("NOPE!", out _, out _) && !Kettle.Net.RoomCode.TryDecode("", out _, out _), "garbage is not a code");
        var lan = Kettle.Net.RoomCode.LocalLanAddress();
        Ok(lan != null && lan.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork, "an IPv4 LAN address for codes (or loopback)");
    }

    static int Multi()
    {
        RoomCodes();
        NetSystems.HostListenAddress = "127.0.0.1";
        DisconnectTimeoutField.SetValue(nm.NetworkConfig.NetworkTransport, 2000);   // a killed peer is dropped after ~2 s
        var task = MultiplayerService.Instance.CreateSessionAsync(new SessionOptions { MaxPlayers = 8 });
        Ok(task.IsCompletedSuccessfully && nm.IsHost, "multi: host started");
        string code = task.Result.Code;

        var connected = new List<ulong>();
        var disconnected = new List<ulong>();
        nm.OnClientConnectedCallback += id => { if (id != NetworkManager.ServerClientId) connected.Add(id); };
        nm.OnClientDisconnectCallback += id => { if (id != NetworkManager.ServerClientId) disconnected.Add(id); };
        var synced = new List<ulong>();
        var pawns = new Dictionary<ulong, NetworkObject>();
        bool inArena = false;
        SceneEvent loadDone = null;
        void SpawnPawn(ulong id)
        {
            var no = Object.Instantiate(pawnPrefab, new Vector3(id, 0, 0), Quaternion.identity).GetComponent<NetworkObject>();
            no.SpawnAsPlayerObject(id);
            pawns[id] = no;
        }
        // Like Bards' PlayerSpawner: late joiners get their player once they are synchronized.
        nm.SceneManager.OnSceneEvent += e =>
        {
            if (e.SceneEventType == SceneEventType.SynchronizeComplete && e.ClientId != NetworkManager.ServerClientId)
            {
                synced.Add(e.ClientId);
                if (inArena) SpawnPawn(e.ClientId);
            }
            if (e.SceneEventType == SceneEventType.LoadEventCompleted) loadDone = e;
        };

        Process a = null, b = null, c = null;
        try
        {
            a = StartPeer("A", code);
            if (!WaitFor(() => synced.Count == 1, "multi: peer A connected and synchronized", 20)) return Finish(a, b, c);
            ulong idA = connected[0];
            b = StartPeer("B", code);
            if (!WaitFor(() => synced.Count == 2, "multi: peer B connected and synchronized", 20)) return Finish(a, b, c);
            ulong idB = connected[1];
            Ok(nm.ConnectedClientsIds.Count == 3 && idA != idB, $"multi: host + 2 peers connected (A = {idA}, B = {idB})");

            nm.SceneManager.LoadScene("Arena", LoadSceneMode.Single);
            if (!WaitFor(() => loadDone != null, "multi: networked scene load with two peers", 15)) return Finish(a, b, c);
            Ok(loadDone.ClientsThatCompleted.Count == 3 && loadDone.ClientsThatTimedOut.Count == 0, "multi: host and both peers completed the load");
            inArena = true;
            SpawnPawn(NetworkManager.ServerClientId); SpawnPawn(idA); SpawnPawn(idB);
            var counter = Find<SceneCounter>(_ => true);
            // A's prop goes with A; B's prop outlives B (DontDestroyWithOwner) and goes back to the server.
            var propA = Object.Instantiate(pawnPrefab, new Vector3(0, 0, 5), Quaternion.identity).GetComponent<NetworkObject>();
            propA.SpawnWithOwnership(idA);
            var propB = Object.Instantiate(pawnPrefab, new Vector3(0, 0, 6), Quaternion.identity).GetComponent<NetworkObject>();
            propB.DontDestroyWithOwner = true;
            propB.SpawnWithOwnership(idB);
            var hp = pawns[NetworkManager.ServerClientId].GetComponent<Pawn>();
            var pa = pawns[idA].GetComponent<Pawn>();
            var pb = pawns[idB].GetComponent<Pawn>();
            hp.DisplayName.Value = new FixedString64Bytes("host pawn");
            counter.Count.Value = 5;
            Ok(nm.ConnectedClients[idA].PlayerObject == pawns[idA] && nm.ConnectedClients[idB].OwnedObjects.Contains(propB), "multi: player and owned objects per client");

            WaitFor(() => pa.Score.Value == 100 + (int)idA && pb.Score.Value == 100 + (int)idB, "multi: both peers' owner-written variables reach the host", 15);
            WaitFor(() => pa.PingsReceived >= 1 && pb.PingsReceived >= 1, "multi: both peers' SendTo.Server RPCs", 10);
            WaitFor(() => pa.ShoutsReceived >= 1 && pb.ShoutsReceived >= 1, "multi: both peers' NotMe RPCs reach the host", 10);
            WaitFor(() => Near(pa.transform, new Vector3(10 * idA, 0, 1)) && Near(pb.transform, new Vector3(10 * idB, 0, 1)), "multi: both peers' transforms move on the host", 10);

            // A leaves cleanly (and later joins again by itself).
            if (!WaitFor(() => disconnected.Contains(idA), "multi: peer A left", 30)) return Finish(a, b, c);
            WaitFor(() => !pawns[idA] && !propA, "multi: A's player and owned object destroyed on the host", 5);
            Ok(!nm.ConnectedClients.ContainsKey(idA), "multi: A no longer in ConnectedClients");

            // B saw A go (it says so with Score 500); then B is killed and must be timed out.
            if (!WaitFor(() => pb.Score.Value == 500, "multi: peer B saw A's objects go", 20)) return Finish(a, b, c);
            b.Kill();
            double killedAt = clock.Elapsed.TotalSeconds;
            if (!WaitFor(() => disconnected.Contains(idB), "multi: killed peer B timed out", 15)) return Finish(a, b, c);
            double took = clock.Elapsed.TotalSeconds - killedAt;
            Ok(took > 1 && took < 10, $"multi: timeout after {took:F1} s");
            WaitFor(() => !pawns[idB], "multi: B's player destroyed on the host", 5);
            Ok(propB && propB.IsSpawned && propB.OwnerClientId == NetworkManager.ServerClientId, "multi: B's DontDestroyWithOwner object now belongs to the server");

            // State a late joiner must get from its synchronization snapshot.
            hp.DisplayName.Value = new FixedString64Bytes("late");
            hp.Lines.Add(new FixedString128Bytes("one"));
            hp.Lines.Add(new FixedString128Bytes("two"));
            hp.Lines.Add(new FixedString128Bytes("three"));
            counter.Count.Value = 99;
            hp.transform.position = new Vector3(3, 0, 3);
            Pump(0.3);
            c = StartPeer("C", code);

            // C leaves once it has its pawn; then the host goes away under the rejoined A.
            WaitFor(() => c.HasExited && nm.ConnectedClientsIds.Count == 2, "multi: late C left", 60);
            Ok(disconnected.Count == 3 && connected.Count == 4, $"multi: four joins, three leaves ({string.Join(",", connected)} / {string.Join(",", disconnected)})");
            Pump(0.2);
            Ok(nm.SpawnManager.SpawnedObjects.Count == 4, $"multi: left on the host: the in-scene object, the host's and A's pawns, B's kept prop ({nm.SpawnManager.SpawnedObjects.Count})");
            nm.Shutdown();
            Pump(0.5);   // the deferred shutdown runs on the next network update: despawns, says goodbye to A
            return Finish(a, b, c);
        }
        finally
        {
            if (b != null && !b.HasExited) b.Kill();
        }
    }

    static int Finish(Process a, Process b, Process c)
    {
        foreach (var (p, n) in new[] { (a, "A"), (c, "C") })
        {
            if (p == null) continue;
            if (!p.WaitForExit(20000)) { p.Kill(); Ok(false, $"peer {n} exited"); }
            else Ok(p.ExitCode == 0, $"peer {n} passed (exit code {p.ExitCode})");
        }
        if (b != null && !b.HasExited) b.Kill();
        nm.Shutdown();
        Pump(0.2);
        Ok(!nm.IsListening, "host shut down");
        Console.WriteLine($"[{role}] {checks - fails}/{checks} checks passed");
        return fails == 0 ? 0 : 1;
    }

    static int Peer(string name, string code)
    {
        var join = MultiplayerService.Instance.JoinSessionByCodeAsync(code);
        if (!WaitFor(() => join.IsCompleted, "joined", 20) || !join.IsCompletedSuccessfully) { Ok(false, "join failed: " + join.Exception?.InnerException?.Message); return Done(); }
        ulong me = nm.LocalClientId;
        Ok(nm.IsConnectedClient && me != NetworkManager.ServerClientId, "approved as client " + me);
        if (name == "C") return LateJoiner(me);

        if (!WaitFor(() => SceneManager.GetActiveScene().name == "Arena" && Players().Count == 3 && MyPawn() != null, "three player pawns, one mine", 20)) return Done();
        var mine = MyPawn();
        var host = PlayerOf(NetworkManager.ServerClientId);
        var other = Players().Find(p => p.OwnerClientId != NetworkManager.ServerClientId && p.OwnerClientId != me);
        ulong otherId = other.OwnerClientId;
        Ok(mine.NetworkObject.IsLocalPlayer && nm.LocalClient.PlayerObject == mine.NetworkObject && host != null, $"own pawn is the local player; the other peer is client {otherId}");
        var counter = Find<SceneCounter>(x => x.IsSpawned);

        mine.Score.Value = 100 + (int)me;
        mine.PingRpc(41);
        mine.ShoutRpc((byte)me, 7, new FixedString32Bytes("from " + name));
        mine.transform.position = new Vector3(10 * me, 0, 1);
        WaitFor(() => other.Score.Value == 100 + (int)otherId, "the other peer's owner-written variable (relayed by the host)", 15);
        WaitFor(() => other.ShoutsReceived >= 1 && other.LastShout == $"{otherId}/7/from {(name == "A" ? "B" : "A")}", "the other peer's NotMe RPC (relayed)", 15);
        WaitFor(() => mine.PongsReceived >= 1 && other.PongsReceived >= 1, "ClientsAndHost replies to both peers' pings", 15);
        WaitFor(() => Near(other.transform, new Vector3(10 * otherId, 0, 1)), "the other peer's transform (relayed)", 15);
        WaitFor(() => host.DisplayName.Value.ToString() == "host pawn" && counter != null && counter.Count.Value == 5, "host-written variables", 15);
        if (name == "A") return LeaveAndRejoin(code, me, otherId);

        // B: A leaves; its player and its owned object go here too.
        var aPawn = other.NetworkObject;
        var aProp = PropOf(otherId);
        Ok(aProp != null && PropOf(me) != null, "both peers' owned objects are visible");
        if (!WaitFor(() => !aPawn && !aProp, "A left: its player and owned object destroyed here", 30)) return Done();
        WaitFor(() => !System.Linq.Enumerable.Contains(nm.ConnectedClientsIds, otherId), "A gone from ConnectedClientsIds", 5);
        mine.Score.Value = 500;   // tells the host; it kills this process next
        Pump(30);
        Ok(false, "B was not killed");
        return Done();
    }

    static int LeaveAndRejoin(string code, ulong oldId, ulong peerB)
    {
        bool stopped = false;
        Action<bool> onStopped = _ => stopped = true;
        nm.OnClientStopped += onStopped;
        nm.Shutdown();
        WaitFor(() => stopped && !nm.IsListening, "A left (clean shutdown)", 5);
        nm.OnClientStopped -= onStopped;
        Ok(Find<Pawn>(p => p.IsSpawned) == null && Find<SceneCounter>(x => x.IsSpawned) == null, "nothing spawned after leaving");
        Pump(0.5);

        var join = MultiplayerService.Instance.JoinSessionByCodeAsync(code);
        if (!WaitFor(() => join.IsCompleted, "A joined again", 20) || !join.IsCompletedSuccessfully) { Ok(false, "rejoin failed: " + join.Exception?.InnerException?.Message); return Done(); }
        ulong me = nm.LocalClientId;
        Ok(me != oldId && me != peerB, $"rejoined as client {me} (was {oldId})");
        var host = PlayerOf(NetworkManager.ServerClientId);
        var counter = Find<SceneCounter>(x => x.IsSpawned);
        Ok(host != null && host.DisplayName.Value.ToString() == "host pawn" && counter != null && counter.Count.Value == 5, "the snapshot has the host's current values");
        Ok(PlayerOf(oldId) == null && PropOf(oldId) == null, "nothing of the old A is left");
        WaitFor(() => MyPawn() != null, "a new player pawn after rejoining", 10);
        WaitFor(() => host.DisplayName.Value.ToString() == "late" && host.Lines.Count == 3 && counter.Count.Value == 99, "later host updates arrive", 40);
        WaitFor(() => Players().Exists(p => p.OwnerClientId != NetworkManager.ServerClientId && p.OwnerClientId != me && p.OwnerClientId != peerB), "the late joiner's pawn appears", 40);
        WaitFor(() => PlayerOf(peerB) == null, "B's pawn is gone", 10);
        // The host shuts down: this client stops by itself and its spawned objects go.
        stopped = false;
        nm.OnClientStopped += _ => stopped = true;
        WaitFor(() => stopped && !nm.IsListening, "the host went away: client stopped (OnClientStopped)", 60);
        Ok(!string.IsNullOrEmpty(nm.DisconnectReason), "DisconnectReason: " + nm.DisconnectReason);
        Pump(0.2);
        Ok(Find<Pawn>(p => p.IsSpawned) == null && Find<Pawn>(_ => true) == null, "every pawn despawned and destroyed");
        return Done();
    }

    static int LateJoiner(ulong me)
    {
        // Checked in the frame the join completed: these values can only have come with the synchronization snapshot.
        var host = PlayerOf(NetworkManager.ServerClientId);
        var counter = Find<SceneCounter>(x => x.IsSpawned);
        Ok(SceneManager.GetActiveScene().name == "Arena", "late joiner loaded the host's scene");
        Ok(host != null && host.DisplayName.Value.ToString() == "late" && host.Lines.Count == 3 && host.Lines[2].ToString() == "three", "host pawn's variables from the snapshot");
        Ok(counter != null && counter.Count.Value == 99, "in-scene object's variable from the snapshot");
        Ok(host != null && Near(host.transform, new Vector3(3, 0, 3)), "host pawn's pose from the snapshot");
        Ok(nm.SpawnManager.SpawnedObjects.Count == 4, $"four spawned objects: in-scene, host pawn, rejoined A's pawn, B's kept prop ({nm.SpawnManager.SpawnedObjects.Count})");
        Ok(Players().Count == 2, "two players before our own: the host and the rejoined A, none of the leavers");
        var prop = Find<Pawn>(p => p.IsSpawned && !p.NetworkObject.IsPlayerObject);
        Ok(prop != null && prop.OwnerClientId == NetworkManager.ServerClientId && prop.NetworkObject.DontDestroyWithOwner, "B's kept prop belongs to the server");
        WaitFor(() => MyPawn() != null, "own player pawn spawned", 10);
        WaitFor(() => Near(host.transform, new Vector3(3, 0, 3)), "host pawn stays at its pose", 2);
        nm.Shutdown();
        Pump(0.3);
        return Done();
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
