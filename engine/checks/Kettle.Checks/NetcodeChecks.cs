using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using Kettle.Net;
using Kettle.Unity.Import;

namespace Kettle.Checks;

/// <summary>Unity Netcode's API as Bards uses it (job 4 of the networking lane): a Unity-style script goes through the
/// converter (its [Rpc] methods get their send line and receiver) and runs on a host and two players over UDP in one
/// process. One check per part: netcode-manager, netcode-rpc, netcode-list, netcode-serialize, netcode-transform,
/// netcode-scenes.</summary>
static class NetcodeChecks
{
    // a Unity script, as a game written for Unity's Netcode has it
    const string Script = """
    using UnityEngine;
    using Unity.Netcode;
    using Unity.Netcode.Components;

    public struct Hit : INetworkSerializable
    {
        public int amount;
        public string who;
        public Vector3 at;
        public int[] notes;
        public FixedString32Bytes tune;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref amount);
            serializer.SerializeValue(ref who);
            serializer.SerializeValue(ref at);
            serializer.SerializeValue(ref notes);
            serializer.SerializeValue(ref tune);
        }
    }

    public class Bell : NetworkBehaviour
    {
        public int rung, waves, owned, lost, gained, changed, adds, removes, values, heard, notes, spawns;
        public string lastWho, tune;
        public Vector3 lastAt;
        public ulong lastSender = 99;
        public NetworkList<int> marks = new NetworkList<int>();
        public NetworkList<int> path = new NetworkList<int>(null, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        public override void OnNetworkSpawn()
        {
            spawns++;
            marks.OnListChanged += Changed;
        }

        void Changed(NetworkListEvent<int> e)
        {
            if (e.Type == NetworkListEvent<int>.EventType.Add || e.Type == NetworkListEvent<int>.EventType.Insert) adds++;
            if (e.Type == NetworkListEvent<int>.EventType.RemoveAt) removes++;
            if (e.Type == NetworkListEvent<int>.EventType.Value) values++;
        }

        public override void OnGainedOwnership() { gained++; }
        public override void OnLostOwnership() { lost++; }
        protected override void OnOwnershipChanged(ulong previous, ulong current) { changed++; }

        [Rpc(SendTo.Server)]
        public void RingRpc(int times, RpcParams rpcParams = default)
        {
            rung += times;
            lastSender = rpcParams.Receive.SenderClientId;
            marks.Add(times);
        }

        [Rpc(SendTo.NotMe)]
        public void WaveRpc(Vector3 at) { waves++; lastAt = at; }

        [Rpc(SendTo.Everyone, Delivery = RpcDelivery.Unreliable)]
        public void HitRpc(Hit hit)
        {
            heard += hit.amount;
            lastWho = hit.who;
            notes = hit.notes == null ? -1 : hit.notes.Length;
            tune = hit.tune.ToString();
        }

        [Rpc(SendTo.Owner)]
        public void PokeRpc() => owned++;

        [Rpc(SendTo.Server, RequireOwnership = true)]
        public void ClaimRpc() { rung += 100; }
    }

    public class Strings : NetworkBehaviour
    {
        public int plucked;
        [Rpc(SendTo.ClientsAndHost)]
        public void PluckRpc(int n) { plucked += n; }
    }

    public class ClientNetworkTransform : NetworkTransform
    {
        protected override bool OnIsServerAuthoritative() { return false; }
    }
    """;

    const string Field = """
    {"kettle": "scene", "version": 2, "name": "field", "objects": [
      {"$id": "6e63000000000001", "name": "Ground", "components": [{"$type": "Transform", "$id": "6e63000100000001"}]},
      {"$id": "6e63000000000002", "name": "Gate", "components": [
        {"$type": "Transform", "$id": "6e63000100000002", "localPosition": [0, 0, 5]},
        {"$type": "NetworkObject", "$id": "6e63000100000003"},
        {"$type": "Bell", "$id": "6e63000100000004"}
      ]}
    ]}
    """;

    const string Hill = """
    {"kettle": "scene", "version": 2, "name": "hill", "objects": [
      {"$id": "6e63100000000001", "name": "Well", "components": [
        {"$type": "Transform", "$id": "6e63100100000001", "localPosition": [3, 0, 3]},
        {"$type": "NetworkObject", "$id": "6e63100100000002"},
        {"$type": "Bell", "$id": "6e63100100000003"}
      ]}
    ]}
    """;

    const string Hero = """
    {"kettle": "scene", "version": 2, "name": "Hero", "objects": [
      {"$id": "6865726f00000001", "name": "Hero", "components": [
        {"$type": "Transform", "$id": "6865726f01000001"},
        {"$type": "NetworkObject", "$id": "6865726f01000002"},
        {"$type": "ClientNetworkTransform", "$id": "6865726f01000003"},
        {"$type": "Bell", "$id": "6865726f01000004"}
      ]},
      {"$id": "6865726f00000002", "name": "Lute", "parent": {"$ref": "6865726f00000001"}, "components": [
        {"$type": "Transform", "$id": "6865726f01000005"},
        {"$type": "Strings", "$id": "6865726f01000006"}
      ]}
    ]}
    """;

    const string Horse = """
    {"kettle": "scene", "version": 2, "name": "Horse", "objects": [
      {"$id": "686f727300000001", "name": "Horse", "components": [
        {"$type": "Transform", "$id": "686f727301000001"},
        {"$type": "NetworkObject", "$id": "686f727301000002", "DontDestroyWithOwner": true},
        {"$type": "ClientNetworkTransform", "$id": "686f727301000003"},
        {"$type": "Bell", "$id": "686f727301000004"}
      ]}
    ]}
    """;

    // NGO's inspector settings saved on a game's ClientNetworkTransform, as a converted scene has them
    const string Cart = """
    {"kettle": "scene", "version": 2, "name": "Cart", "objects": [
      {"$id": "6361727400000001", "name": "Cart", "components": [
        {"$type": "Transform", "$id": "6361727401000001"},
        {"$type": "NetworkObject", "$id": "6361727401000002"},
        {"$type": "ClientNetworkTransform", "$id": "6361727401000003", "SyncPositionY": false, "SyncRotAngleX": false, "SyncRotAngleZ": false,
         "Interpolate": false, "PositionThreshold": 0.5, "RotAngleThreshold": 5, "AuthorityMode": "Server",
         "SyncScaleX": false, "ScaleThreshold": 0.02, "UseHalfFloatPrecision": true, "UseQuaternionSynchronization": true,
         "UseQuaternionCompression": true, "SlerpPosition": true, "SwitchTransformSpaceWhenParented": true, "TickSyncChildren": true,
         "UseUnreliableDeltas": true, "NetworkTransformExpanded": true, "AutoOwnerAuthorityTickOffset": false,
         "PositionLerpSmoothing": false, "RotationLerpSmoothing": true, "ScaleLerpSmoothing": true, "PositionInterpolationType": "SmoothDampening", "PositionMaxInterpolationTime": 0.2}
      ]}
    ]}
    """;

    const string Lantern = """
    {"kettle": "scene", "version": 2, "name": "Lantern", "objects": [
      {"$id": "6c616e7400000001", "name": "Lantern", "components": [
        {"$type": "Transform", "$id": "6c616e7401000001"},
        {"$type": "NetworkObject", "$id": "6c616e7401000002"},
        {"$type": "NetworkTransform", "$id": "6c616e7401000003", "InLocalSpace": true, "AuthorityMode": "Server"}
      ]}
    ]}
    """;

    static Assembly game;
    static string rewritten;

    /// <summary>The script through the converter, compiled against Kettle (once).</summary>
    static Assembly Game()
    {
        lock (Script)
        {
            if (game != null) return game;
            var rewriter = new ScriptRewriter();
            var files = new Dictionary<string, string> { ["Assets/Scripts/Bell.cs"] = Script };
            rewritten = rewriter.Rewrite(files, out var errors)["Assets/Scripts/Bell.cs"];
            if (errors.Count > 0) throw new CheckFailed("the Netcode script doesn't compile after the converter: " + string.Join("; ", errors.Take(4)) + "\n" + rewritten);
            var bytes = ScriptRewriter.Build(files, new ScriptRewriter(), "Netcode.Scripts", out errors)
                ?? throw new CheckFailed("the Netcode script doesn't build: " + string.Join("; ", errors.Take(4)));
            return game = Assembly.Load(bytes);
        }
    }

    static (string, SceneData)? FindScene(string name) => name switch
    {
        "field" => ("scenes/field.scene.json", SceneFormat.Read(Field, "field")),
        "hill" => ("scenes/hill.scene.json", SceneFormat.Read(Hill, "hill")),
        _ => null,
    };

    static Runtime Machine(out NetworkSession net, string scene = "field")
    {
        var r = new Runtime { Deterministic = true };
        net = NetModule.Register(r);
        r.Types.Register(Game());
        r.FindScene = FindScene;
        r.FindPrefab = p => p switch
        {
            "hero.prefab.json" => SceneFormat.Read(Hero, "hero"),
            "horse.prefab.json" => SceneFormat.Read(Horse, "horse"),
            "cart.prefab.json" => SceneFormat.Read(Cart, "cart"),
            "lantern.prefab.json" => SceneFormat.Read(Lantern, "lantern"),
            _ => null,
        };
        var (path, data) = FindScene(scene)!.Value;
        r.Load(data, path);
        return r;
    }

    /// <summary>A host and players over UDP in one process, Bards' way: no player prefab; the host spawns a hero
    /// for each client as it connects (Instantiate, then SpawnAsPlayerObject).</summary>
    sealed class Room : IDisposable
    {
        public readonly List<Runtime> R = new();
        public readonly List<NetworkSession> S = new();
        public readonly List<ulong> HostHeard = new();
        public bool AutoHeroes = true;

        public Room(int players, bool join = true)
        {
            var a = Machine(out var host);
            R.Add(a); S.Add(host);
            host.Manager.OnClientConnectedCallback += id =>
            {
                HostHeard.Add(id);
                if (AutoHeroes) SpawnHero(id);
            };
            Expect.That(host.Host(0, "127.0.0.1"), "hosts: " + host.Ended);
            for (int i = 0; i < players; i++) { var b = Machine(out var p); R.Add(b); S.Add(p); }
            if (join) for (int i = 1; i <= players; i++) Join(i);
        }

        public NetworkObject SpawnHero(ulong id)
        {
            var copy = R[0].ActiveScene.Clone(R[0].Prefab("hero.prefab.json"));
            var o = copy.GetComponent<NetworkObject>();
            o.SpawnAsPlayerObject(id);
            return o;
        }

        public void Join(int i)
        {
            Expect.That(S[i].Join("127.0.0.1", S[0].Port), "joins");
            Expect.That(Until(() => S[i].Synced && S[i].Manager.SpawnManager.GetLocalPlayerObject() != null), $"player {i} joined and has its hero: {S[i].Describe()}");
        }

        public void Step() { foreach (var r in R) r.Step(); Thread.Sleep(1); }

        public bool Until(Func<bool> done, double seconds = 5)
        {
            var sw = Stopwatch.StartNew();
            while (!done() && sw.Elapsed.TotalSeconds < seconds) Step();
            return done();
        }

        public void Settle(int frames = 20) { for (int i = 0; i < frames; i++) Step(); }

        /// <summary>Machine <paramref name="m"/>'s copy of an object.</summary>
        public NetworkObject On(int m, NetworkObject o) => S[m].Objects.TryGetValue(o.netId, out var x) ? x : null;
        public dynamic Bell(int m, NetworkObject o) => Comp(On(m, o), "Bell");
        public dynamic Gate(int m) => Comp(R[m].ActiveScene.Find("Gate").GetComponent<NetworkObject>(), "Bell");
        public NetworkObject Hero(int m, int ofClient) => S[m].Manager.SpawnManager.GetPlayerNetworkObject((ulong)ofClient);

        public void Dispose() { for (int i = S.Count - 1; i >= 0; i--) S[i].Shutdown(); }
    }

    static dynamic Comp(NetworkObject o, string type) =>
        o?.entity.components.FirstOrDefault(c => c.GetType().Name == type) ?? (object)o?.entity.children.SelectMany(c => c.components).FirstOrDefault(c => c.GetType().Name == type);

    [Check("netcode-manager", Order = 73)]
    static void Manager()
    {
        using var room = new Room(2, join: false);
        var (a, host) = (room.R[0], room.S[0]);
        var m = host.Manager;
        Expect.That(m.IsHost && m.IsServer && m.IsClient && m.IsListening && m.LocalClientId == 0, "the host's NetworkManager says host, server and client 0");
        Expect.Equal("0", string.Join(",", room.HostHeard), "OnClientConnectedCallback for the host itself at start");
        a.Step();
        Expect.That(NetworkManager.Singleton == m, "NetworkManager.Singleton is the running game's (the host's, after its frame)");
        var p1 = room.S[1].Manager;
        Expect.That(!p1.IsListening && !p1.IsServer && !p1.IsClient && !p1.IsHost, "a player's manager before joining: not listening, not server, not client");

        var heard1 = new List<ulong>();
        var heard2 = new List<ulong>();
        p1.OnClientConnectedCallback += id => heard1.Add(id);
        room.S[2].Manager.OnClientConnectedCallback += id => heard2.Add(id);
        room.Join(1);
        room.Join(2);
        room.R[1].Step();
        Expect.That(NetworkManager.Singleton == p1, "Singleton follows the runtime that ran last (each machine its own)");
        Expect.That(p1.IsClient && !p1.IsServer && !p1.IsHost && p1.IsConnectedClient && p1.LocalClientId == 1, "player 1's manager: a connected client, 1");
        Expect.Equal("0,1,2", string.Join(",", room.HostHeard), "the host heard each client connect");
        Expect.That(heard1.SequenceEqual(new ulong[] { 1 }) && heard2.SequenceEqual(new ulong[] { 2 }), $"each player heard its own connection: {string.Join(",", heard1)} / {string.Join(",", heard2)}");
        Expect.That(room.Until(() => string.Join(",", p1.ConnectedClientsIds) == "0,1,2"), "ConnectedClientsIds on host and players: " + string.Join(",", p1.ConnectedClientsIds));
        Expect.Equal("0,1,2", string.Join(",", m.ConnectedClientsIds), "the host's ConnectedClientsIds");
        Expect.Equal("0,1,2", string.Join(",", room.S[2].Manager.ConnectedClientsIds), "player 2's");
        Expect.That(m.ConnectedClients.Count == 3 && m.ConnectedClients[1].PlayerObject?.OwnerClientId == 1, "ConnectedClients with player objects (host)");

        // the spawn manager and the player objects
        var mine = p1.SpawnManager.GetLocalPlayerObject();
        Expect.That(mine.IsPlayerObject && mine.IsLocalPlayer && mine.IsOwner && mine.OwnerClientId == 1 && mine.NetworkObjectId != 0 && mine.IsSceneObject == false,
            "player 1's hero: IsPlayerObject, IsLocalPlayer, OwnerClientId 1, a network ID, not a scene object");
        var onHost = m.SpawnManager.SpawnedObjects[mine.NetworkObjectId];
        Expect.That(onHost.IsPlayerObject && !onHost.IsLocalPlayer && !onHost.IsOwner && m.SpawnManager.GetPlayerNetworkObject(1) == onHost, "the host's copy: someone else's player object");
        Expect.That(m.SpawnManager.SpawnedObjects.Count == 4 && p1.SpawnManager.SpawnedObjects.Count == 4 && room.S[2].Manager.SpawnManager.SpawnedObjects.Count == 4,
            "SpawnedObjects: the gate and three heroes on every machine");
        var gate = room.Gate(1);
        Expect.That(gate.NetworkObject.IsSceneObject == true && gate.NetworkObject.IsOwnedByServer && gate.OwnerClientId == 0UL && !gate.IsServer && gate.IsClient,
            "a scene object, owned by the server, seen from a player");
        Expect.That(room.Bell(1, mine).spawns == 1 && room.Bell(0, mine).spawns == 1, "OnNetworkSpawn once on each machine for a spawned player object");
        var copy = room.R[0].ActiveScene.Clone(room.R[0].Prefab("hero.prefab.json")).GetComponent<NetworkObject>();
        room.Step();
        Expect.That(!copy.IsSpawned && Comp(copy, "Bell").spawns == 0, "an Instantiated copy waits for Spawn (no OnNetworkSpawn yet)");
        copy.Spawn();
        Expect.That(copy.IsSpawned && copy.OwnerClientId == 0 && !copy.IsPlayerObject && Comp(copy, "Bell").spawns == 1, "Spawn() puts it on the network, owned by the host");
        Expect.That(room.Until(() => room.On(2, copy) != null), "and it reaches the players");
        copy.Despawn();
        Expect.That(room.Until(() => room.On(1, copy) == null && room.On(2, copy) == null), "Despawn() takes it from everyone");

        // leaving: the host hears it, the others' lists follow; then the host closes the room
        var left = new List<ulong>();
        m.OnClientDisconnectCallback += id => left.Add(id);
        room.S[2].Shutdown();
        Expect.That(room.Until(() => left.Count == 1 && string.Join(",", p1.ConnectedClientsIds) == "0,1"), $"the host heard player 2 leave ({string.Join(",", left)}); player 1's list: {string.Join(",", p1.ConnectedClientsIds)}");
        var mineLeft = new List<ulong>();
        p1.OnClientDisconnectCallback += id => mineLeft.Add(id);
        host.Shutdown();
        Expect.That(room.Until(() => mineLeft.Count == 1), "player 1 heard its own disconnect when the host closed");
        Expect.That(mineLeft[0] == 1 && !p1.IsListening && !m.IsListening && m.ConnectedClientsIds.Count == 0, "both stopped listening");
        Note.Add("NetworkManager: Singleton per runtime, IsHost/IsServer/IsClient, LocalClientId, ConnectedClientsIds on every machine, connect and disconnect callbacks, SpawnManager, SpawnAsPlayerObject, Spawn, Despawn");
    }

    [Check("netcode-rpc", Order = 74)]
    static void Rpcs()
    {
        Game();
        Expect.That(rewritten.Contains("if (!__RpcSend(__RpcBegin(nameof(RingRpc))?.Arg(times), ref rpcParams)) return;") && rewritten.Contains("static void __Rpc_RingRpc("),
            "the converter gives an [Rpc] method its send line and receiver:\n" + rewritten);
        using var room = new Room(2);
        var gate = new[] { room.Gate(0), room.Gate(1), room.Gate(2) };

        // SendTo.Server, with RpcParams: runs on the host only, which knows who sent it
        gate[1].RingRpc(2);
        Expect.That(room.Until(() => gate[0].rung == 2), "SendTo.Server from player 1 ran on the host");
        Expect.That(gate[0].lastSender == 1UL && gate[1].rung == 0 && gate[2].rung == 0, $"only there, and RpcParams says player 1 sent it ({gate[0].lastSender})");
        // SendTo.NotMe: everyone but the caller
        gate[2].WaveRpc(new Vector3(1, 2, 3));
        Expect.That(room.Until(() => gate[0].waves == 1 && gate[1].waves == 1), "SendTo.NotMe from player 2 ran on the host and player 1");
        room.Settle();
        Expect.That(gate[2].waves == 0 && gate[1].lastAt == new Vector3(1, 2, 3), "not on player 2; the vector arrived");
        gate[0].WaveRpc(Vector3.One);
        Expect.That(room.Until(() => gate[1].waves == 2 && gate[2].waves == 1) && gate[0].waves == 1, "NotMe from the host: both players, not the host");
        // SendTo.Everyone, unreliable, with an INetworkSerializable: at once on the caller, then everywhere
        gate[1].HitRpc(Hit(3, "bo", new[] { 1, 2 }));
        Expect.That(gate[1].heard == 3, "SendTo.Everyone runs on the caller at once");
        Expect.That(room.Until(() => gate[0].heard == 3 && gate[2].heard == 3), "and on the host and the other player (unreliable)");
        Expect.That(gate[2].lastWho == "bo" && gate[2].notes == 2 && gate[2].tune == "do-re", "its INetworkSerializable argument arrived whole");

        // SendTo.Owner: wherever the object's owner is
        var hero1 = room.Hero(0, 1);
        var heroBells = new[] { room.Bell(0, hero1), room.Bell(1, hero1), room.Bell(2, hero1) };
        heroBells[0].PokeRpc();
        Expect.That(room.Until(() => heroBells[1].owned == 1), "SendTo.Owner from the host ran on the owner (player 1)");
        heroBells[2].PokeRpc();
        Expect.That(room.Until(() => heroBells[1].owned == 2), "and from player 2, by way of the host");
        heroBells[1].PokeRpc();
        Expect.That(heroBells[1].owned == 3, "the owner's own call runs at once");
        room.Settle();
        Expect.That(heroBells[0].owned == 0 && heroBells[2].owned == 0, "nowhere else");

        // RequireOwnership: refused for someone else's object, let through for one's own
        gate[2].ClaimRpc();
        room.Settle();
        Expect.Equal(2, (int)gate[0].rung, "a RequireOwnership RPC on the host's object, from a player, is refused");
        heroBells[1].ClaimRpc();
        Expect.That(room.Until(() => heroBells[0].rung == 100), "on its own object it reaches the host");

        // a networked behaviour on a child object
        var strings = new[] { Comp(room.On(0, hero1), "Strings"), Comp(room.On(1, hero1), "Strings"), Comp(room.On(2, hero1), "Strings") };
        strings[2].PluckRpc(4);
        Expect.That(room.Until(() => strings[0].plucked == 4 && strings[1].plucked == 4 && strings[2].plucked == 4), "an RPC of a behaviour on a child object, ClientsAndHost");

        // a steady RPC every frame allocates next to nothing
        for (int i = 0; i < 200; i++) { gate[1].WaveRpc(new Vector3(i, 0, 0)); room.Step(); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 120; i++) { gate[1].WaveRpc(new Vector3(i, 1, 0)); foreach (var r in room.R) r.Step(); Thread.Sleep(4); }
        long bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / 120;
        Expect.That(bytes <= 16, $"an RPC a frame costs {bytes} bytes a frame (budget 16)");

        // offline (no session): the body runs where this machine would be a target
        var solo = Machine(out _);
        var bell = Comp(solo.ActiveScene.Find("Gate").GetComponent<NetworkObject>(), "Bell");
        solo.Step();
        bell.RingRpc(1);
        bell.WaveRpc(Vector3.One);
        bell.HitRpc(Hit(5, "solo", null));
        Expect.That(bell.rung == 1 && bell.waves == 0 && bell.heard == 5 && bell.notes == -1, "offline: Server and Everyone run here, NotMe doesn't");
        Note.Add($"[Rpc] through the converter: Server with RpcParams, NotMe, Everyone unreliable with an INetworkSerializable, Owner, RequireOwnership, a child's behaviour, offline; {bytes} B a frame");
    }

    static dynamic Hit(int amount, string who, int[] notes)
    {
        var t = Game().GetType("Hit")!;
        var h = Activator.CreateInstance(t)!;
        t.GetField("amount")!.SetValue(h, amount);
        t.GetField("who")!.SetValue(h, who);
        t.GetField("notes")!.SetValue(h, notes);
        t.GetField("tune")!.SetValue(h, new FixedString32Bytes("do-re"));
        return h;
    }

    [Check("netcode-list", Order = 75)]
    static void Lists()
    {
        using var room = new Room(1);
        var gate = new[] { room.Gate(0), room.Gate(1) };
        var marks = gate[0].marks;
        marks.Add(5);
        marks.Add(6);
        marks.Insert(0, 4);
        marks[1] = 7;
        marks.RemoveAt(2);
        Expect.That(room.Until(() => gate[1].marks.ToString() == "[4, 7]"), $"a NetworkList's edits reach the player in order: {gate[1].marks}");
        Expect.That(gate[1].adds == 3 && gate[1].values == 1 && gate[1].removes == 1, $"the player heard each edit (adds {gate[1].adds}, sets {gate[1].values}, removes {gate[1].removes})");
        Expect.That(gate[0].adds == 3 && gate[0].values == 1 && gate[0].removes == 1, "and so did the host, as it wrote them");
        Expect.That(gate[1].marks.Count == 2 && gate[1].marks[1] == 7 && gate[1].marks.Contains(4) && gate[1].marks.IndexOf(7) == 1, "Count, the indexer, Contains, IndexOf");
        gate[1].marks.Add(99);
        room.Settle();
        Expect.Equal("[4, 7]", (string)gate[0].marks.ToString(), "a player can't write the host's list");

        // a player joining later gets the whole list, without events
        var c = Machine(out var late);
        room.R.Add(c);
        room.S.Add(late);
        room.Join(2);
        var lateGate = room.Gate(2);
        Expect.That(lateGate.marks.ToString() == "[4, 7]" && lateGate.adds == 0, $"a late joiner has the list, no events: {lateGate.marks} ({lateGate.adds})");
        // an owner-written list: a player's edits reach the host and the others
        var hero1 = room.Hero(1, 1);
        var path = room.Bell(1, hero1).path;
        path.Add(1);
        path.Add(2);
        path.Remove(1);
        Expect.That(room.Until(() => room.Bell(0, hero1).path.ToString() == "[2]" && room.Bell(2, hero1).path.ToString() == "[2]"), "an owner-written list's edits reach the host and on to the others");
        marks.Clear();
        Expect.That(room.Until(() => lateGate.marks.Count == 0 && gate[1].marks.Count == 0), "Clear");
        Note.Add("NetworkList: add, insert, set, remove, clear in order with NetworkListEvents on every machine; a joiner gets the whole list; owner-written lists");
    }

    [Check("netcode-serialize", Order = 76)]
    static void Serialize()
    {
        var t = Game().GetType("Hit")!;
        object hit = Hit(7, "ändra", new[] { 3, 4, 5 });
        t.GetField("at")!.SetValue(hit, new Vector3(1, 2, 3));
        // what the converter's RPC code does with an INetworkSerializable argument
        var w = NetWriter.Rent();
        typeof(NetcodeChecks).GetMethod(nameof(WriteArg), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(t).Invoke(null, new[] { w, hit });
        var back = typeof(NetcodeChecks).GetMethod(nameof(ReadArg), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(t).Invoke(null, new object[] { new NetReader(w.ToArray()) })!;
        NetWriter.Return(w);
        Expect.That((int)t.GetField("amount")!.GetValue(back)! == 7 && (string)t.GetField("who")!.GetValue(back)! == "ändra"
            && (Vector3)t.GetField("at")!.GetValue(back)! == new Vector3(1, 2, 3) && ((int[])t.GetField("notes")!.GetValue(back)!).SequenceEqual(new[] { 3, 4, 5 })
            && t.GetField("tune")!.GetValue(back)!.ToString() == "do-re", "an INetworkSerializable writes and reads itself: an int, a string, a vector, an array, a fixed string: "
            + string.Join(", ", t.GetFields().Select(f => $"{f.Name}={(f.GetValue(back) is int[] a ? string.Join("/", a) : f.GetValue(back))}")));
        // the BufferSerializer both ways, by hand
        var w2 = NetWriter.Rent();
        var ws = new BufferSerializer<BufferSerializerWriter>(new BufferSerializerWriter(w2));
        int n = 42; string s = null; float[] f = { 0.5f };
        ws.SerializeValue(ref n); ws.SerializeValue(ref s); ws.SerializeValue(ref f);
        var rs = new BufferSerializer<BufferSerializerReader>(new BufferSerializerReader(new NetReader(w2.ToArray())));
        int n2 = 0; string s2 = "x"; float[] f2 = null;
        rs.SerializeValue(ref n2); rs.SerializeValue(ref s2); rs.SerializeValue(ref f2);
        NetWriter.Return(w2);
        Expect.That(ws.IsWriter && !ws.IsReader && rs.IsReader && n2 == 42 && s2 == null && f2.Length == 1 && f2[0] == 0.5f, "BufferSerializer: IsReader/IsWriter, a null string, a float array");
        Note.Add("INetworkSerializable with BufferSerializer and IReaderWriter: numbers, strings (null too), vectors, arrays, fixed strings");
    }

    static void WriteArg<T>(NetWriter w, T v) where T : INetworkSerializable => w.Arg(v);
    static T ReadArg<T>(NetReader r) where T : INetworkSerializable, new() { r.Arg(out T v); return v; }

    [Check("netcode-transform", Order = 77)]
    static void Transforms()
    {
        using var room = new Room(2);
        // a horse the host spawns and rides first, then gives to player 1 (Bards' horse and caravan)
        var horse = room.R[0].ActiveScene.Clone(room.R[0].Prefab("horse.prefab.json"), position: new Vector3(0, 0, 10), rotation: Quaternion.Identity).GetComponent<NetworkObject>();
        horse.Spawn();
        Expect.That(room.Until(() => room.On(1, horse) != null && room.On(2, horse) != null), "the host spawned a horse");
        var cnt = horse.entity.components.OfType<NetworkTransform>().Single();
        Expect.That(cnt.GetType().Name == "ClientNetworkTransform" && !cnt.IsServerAuthoritative() && cnt.AuthorityMode == NetworkTransform.AuthorityModes.Owner,
            "a game's ClientNetworkTransform is an owner-moved NetworkTransform");
        horse.transform.position = new Vector3(2, 0, 10);
        Expect.That(room.Until(() => Near(room.On(1, horse), new Vector3(2, 0, 10)) && Near(room.On(2, horse), new Vector3(2, 0, 10))), "the host moves its horse; both players see it");
        Expect.That(cnt.CanCommitToTransform && !room.On(1, horse).entity.components.OfType<NetworkTransform>().Single().CanCommitToTransform, "only the owner commits to the transform");

        horse.ChangeOwnership(1);
        var b1 = room.Bell(1, horse);
        Expect.That(room.Until(() => b1.gained == 1 && room.On(1, horse).IsOwner), "ChangeOwnership: player 1 gained the horse (OnGainedOwnership)");
        var b0 = room.Bell(0, horse);
        Expect.That(b0.lost == 1 && b0.changed == 1 && room.Bell(2, horse).changed == 1 && room.Bell(2, horse).gained == 0, "the host lost it; everyone heard OnOwnershipChanged");
        // the new rider moves it: its clock is not the host's, and the others follow it all the same
        var ridden = room.On(1, horse);
        for (int i = 1; i <= 30; i++) { ridden.transform.position = new Vector3(2 + i * 0.1f, 0, 10); room.Step(); }
        Expect.That(room.Until(() => Near(horse, new Vector3(5, 0, 10)) && Near(room.On(2, horse), new Vector3(5, 0, 10))), $"the rider moves it; host and player 2 follow exactly ({horse.transform.position})");
        horse.transform.position = new Vector3(-50, 0, 0);
        room.Settle();
        Expect.That(Near(ridden, new Vector3(5, 0, 10)) && Near(horse, new Vector3(5, 0, 10)), "the host, no longer its mover, can't move it (its copy goes back)");
        // a teleport: the followers jump, never glide across
        var seen = new List<float>();
        ridden.entity.components.OfType<NetworkTransform>().Single().Teleport(new Vector3(40, 0, 10), Quaternion.Identity, Vector3.One);
        for (int i = 0; i < 40; i++) { room.Step(); seen.Add(room.On(2, horse).transform.position.X); }
        Expect.That(Near(room.On(2, horse), new Vector3(40, 0, 10)) && seen.All(x => x <= 5.01f || x >= 39.99f), $"Teleport: the others jump there ({string.Join(" ", seen.Select(x => x.ToString("F1")).Distinct())})");

        // the rider leaves: the horse (DontDestroyWithOwner) stays, back with the host; the rider's hero goes
        var hero1 = room.Hero(0, 1);
        room.S[1].Shutdown();
        Expect.That(room.Until(() => horse.IsOwner && room.On(2, horse)?.OwnerClientId == 0 && room.On(2, hero1) == null), "the rider left: the horse stays, the host's again; the rider's hero is gone");
        Expect.That(b0.gained == 1 && horse.IsSpawned, "the host gained it back");
        Note.Add("ClientNetworkTransform (a game's subclass) moved by its owner, ownership changes with the callbacks, a new rider's moves followed exactly, Teleport jumps, DontDestroyWithOwner");
    }

    /// <summary>NGO NetworkTransform's settings as Bards' converted scenes save them: all accepted; the axes, interpolate
    /// on/off, thresholds, local space and AuthorityMode honoured.</summary>
    [Check("netcode-transform-settings", Order = 77)]
    static void TransformSettings()
    {
        using var room = new Room(1);
        int problems = room.R[0].Problems.Count;
        var cart = room.R[0].ActiveScene.Clone(room.R[0].Prefab("cart.prefab.json"), position: new Vector3(0, 0, 20), rotation: Quaternion.Identity).GetComponent<NetworkObject>();
        cart.Spawn();
        Expect.That(room.Until(() => room.On(1, cart) != null), "the host spawned a cart");
        var nt = cart.entity.components.OfType<NetworkTransform>().Single();
        Expect.Equal(problems, room.R[0].Problems.Count, "every setting is a field: " + string.Join("; ", room.R[0].Problems.Skip(problems)));
        Expect.That(nt.UseHalfFloatPrecision && nt.UseQuaternionCompression && nt.TickSyncChildren && !nt.SyncScaleX && nt.ScaleThreshold == 0.02f
            && nt.PositionInterpolationType == NetworkTransform.InterpolationTypes.SmoothDampening && nt.PositionMaxInterpolationTime == 0.2f, "and keeps its saved value");
        // AuthorityMode Server, but the game's subclass says owner (as in Unity, its override wins)
        Expect.That(!nt.IsServerAuthoritative(), "a ClientNetworkTransform stays owner-moved whatever AuthorityMode says");
        var seen = room.On(1, cart);

        // only X and Z of the position, only Y of the rotation; no gliding (Interpolate off)
        cart.transform.position = new Vector3(3, 7, 20);
        cart.transform.rotation = Euler.ToQuaternion(new Vector3(30, 90, 10));
        var xs = new List<float>();
        for (int i = 0; i < 20; i++) { room.Step(); xs.Add(seen.transform.position.X); }
        Expect.That(Vector3.Distance(seen.transform.position, new Vector3(3, 0, 20)) < 1e-4f, $"the player takes X and Z, keeps its own Y: {seen.transform.position}");
        var e = Euler.FromQuaternion(seen.transform.rotation);
        Expect.That(MathF.Abs(e.Y - 90) < 0.01f && MathF.Abs(e.X) < 0.01f && MathF.Abs(e.Z) < 0.01f, $"and only the Y angle: {e}");
        Expect.That(xs.All(x => x == 0 || x == 3), "Interpolate off: it jumps, no gliding (" + string.Join(" ", xs.Distinct()) + ")");

        // a 0.5 m threshold: a slow walk goes in steps of at least 0.5 m, and where it stops is exact
        var steps = new List<float>();
        for (int i = 1; i <= 40; i++)
        {
            cart.transform.position = new Vector3(3 + i * 0.05f, 7, 20);
            room.Step();
            if (steps.Count == 0 || steps[^1] != seen.transform.position.X) steps.Add(seen.transform.position.X);
        }
        room.Settle();
        float last = seen.transform.position.X;
        Expect.That(MathF.Abs(last - 5) < 1e-4f, $"it stops exactly where the host's did ({last})");
        var gaps = steps.Zip(steps.Skip(1), (a, b) => b - a).ToList();
        Expect.That(gaps.Count >= 2 && gaps.All(g => g > 0.5f - 1e-4f), "PositionThreshold: poses at least 0.5 m apart while moving (" + string.Join(" ", steps.Select(x => x.ToString("F2"))) + ")");

        // InLocalSpace: a lantern hung on the gate moves with each machine's own gate (the host's gate isn't networked)
        var gate0 = room.R[0].ActiveScene.Find("Gate").transform;
        gate0.position = new Vector3(0, 0, 50);
        var lantern = room.R[0].ActiveScene.Clone(room.R[0].Prefab("lantern.prefab.json"), position: Vector3.Zero, rotation: Quaternion.Identity).GetComponent<NetworkObject>();
        Expect.That(lantern.entity.components.OfType<NetworkTransform>().Single().IsServerAuthoritative(), "AuthorityMode Server: the host moves the lantern");
        lantern.Spawn();
        Expect.That(room.Until(() => room.On(1, lantern) != null), "the host spawned a lantern");
        var lantern1 = room.On(1, lantern);
        lantern.transform.SetParent(gate0, false);
        lantern1.transform.SetParent(room.R[1].ActiveScene.Find("Gate").transform, false);
        lantern.transform.localPosition = new Vector3(1, 2, 0);
        Expect.That(room.Until(() => Vector3.Distance(lantern1.transform.localPosition, new Vector3(1, 2, 0)) < 1e-4f), $"the player's lantern hangs at the same place on its gate: {lantern1.transform.localPosition}");
        Expect.That(Near(lantern1, new Vector3(1, 2, 5)) && Near(lantern, new Vector3(1, 2, 50)), $"so in the world it's by each machine's gate: {lantern1.transform.position} and {lantern.transform.position}");
        Note.Add($"NGO NetworkTransform settings load as fields; axes (X,Z / Y angle), Interpolate off (jumps), PositionThreshold 0.5 (steps {string.Join(" ", gaps.Select(g => g.ToString("F2")))}), exact stop, InLocalSpace, AuthorityMode");
    }

    static bool Near(NetworkObject o, Vector3 p) => o != null && Vector3.Distance(o.transform.position, p) < 1e-3f;

    [Check("netcode-scenes", Order = 78)]
    static void Scenes()
    {
        using var room = new Room(1);
        room.AutoHeroes = false;
        var events = new List<string>[] { new(), new(), new() };
        void Listen(int m) => room.S[m].Manager.SceneManager.OnSceneEvent += e =>
            events[m].Add($"{e.SceneEventType} {e.SceneName} {e.ClientId}" + (e.SceneEventType == SceneEventType.LoadEventCompleted ? " [" + string.Join(",", e.ClientsThatCompleted) + "]" : ""));
        Listen(0);
        Listen(1);
        // Bards' way: when everyone has the scene, the host spawns each one's hero
        room.S[0].Manager.SceneManager.OnSceneEvent += e =>
        {
            if (e.SceneEventType == SceneEventType.LoadEventCompleted) foreach (var id in e.ClientsThatCompleted) room.SpawnHero(id);
        };
        var status = room.S[0].Manager.SceneManager.LoadScene("hill", LoadSceneMode.Single);
        Expect.Equal(SceneEventProgressStatus.Started, status, "the host starts a scene load for everyone");
        Expect.Equal(SceneEventProgressStatus.ServerOnlyAction, room.S[1].Manager.SceneManager.LoadScene("hill", LoadSceneMode.Single), "a player can't");
        Expect.That(room.Until(() => events[0].Any(e => e.StartsWith("LoadEventCompleted")) && events[1].Any(e => e.StartsWith("LoadEventCompleted"))), "the load completed everywhere");
        Expect.Equal("Load hill 0; LoadComplete hill 0; LoadComplete hill 1; LoadEventCompleted hill 0 [0,1]", string.Join("; ", events[0]), "the host's scene events");
        Expect.Equal("Load hill 1; LoadComplete hill 1; LoadEventCompleted hill 0 [0,1]", string.Join("; ", events[1]), "the player's scene events");
        Expect.That(room.R[0].ActiveScene.name == "hill" && room.R[1].ActiveScene.name == "hill" && room.R[1].ActiveScene.Find("Gate") == null, "both are on the hill, the field gone");
        Expect.That(room.Until(() => room.S[1].Manager.SpawnManager.GetLocalPlayerObject() is { } h && h.entity.scene == room.R[1].ActiveScene), "the heroes spawned after the load, in the new scene");
        var well = room.R[1].ActiveScene.Find("Well").GetComponent<NetworkObject>();
        Expect.That(well.NetworkObjectId == room.R[0].ActiveScene.Find("Well").GetComponent<NetworkObject>().NetworkObjectId && Comp(well, "Bell").spawns == 1, "the new scene's networked object, the same on both");

        // a player joining later, from the field, loads the hill first (Unity's synchronization)
        room.AutoHeroes = true;
        var c = Machine(out var late);
        room.R.Add(c);
        room.S.Add(late);
        Listen(2);
        var hostHeard = events[0].Count;
        room.Join(2);
        Expect.That(room.R[2].ActiveScene.name == "hill" && room.R[2].ActiveScene.Find("Gate") == null, "the late joiner loaded the host's scene");
        Expect.Equal("Synchronize hill 2; SynchronizeComplete hill 2", string.Join("; ", events[2]), "its events");
        Expect.Equal("SynchronizeComplete hill 2", string.Join("; ", events[0].Skip(hostHeard)), "the host heard it synchronize");
        Expect.That(room.S[2].Objects.Count == 4, $"it has the room: the well and three heroes ({room.S[2].Describe()})");
        Note.Add("NetworkSceneManager: the host's LoadScene loads everywhere with Unity's events (Load, LoadComplete per client, LoadEventCompleted with who), players spawned after; a late joiner synchronizes to the host's scene");
    }
}
