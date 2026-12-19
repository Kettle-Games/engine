# Networking lane notes (branch `net`)

New notes go here from 19 Dec (see [README.md](README.md)). Earlier ones are in ../STATUS.md ("Live sessions beyond
one machine", "Online play over Steam", "Netcode on a bad network") and ../QUESTIONS.md.

## Status

### File commands, checkpoints, back and revert in a live session (19 Dec)

8c's other "not yet". `kernel/Kettle.Kernel/SessionServer.cs` and `SessionClient.cs`; check `live-sessions-files`
(no screen, in memory).
- **File commands** (`file create/move/rename/duplicate/delete/label`) go through the shared order like any edit. The
  server and every copy change their disk and save the index right after, as a kernel does alone. Viewers can't; an
  agent only inside its folders (both the old and the new path of a move). Undo takes them back per person.
- A file command **waits for its place** before it touches your disk (an ordinary edit shows at once). So a second file
  command on a file whose first is still on its way is refused here ("no file …"); wait for the first to come back.
  Two people making one path at once: the first in the order wins, the other is refused.
- **A late joiner** (one who gets the snapshot, not the missed ops) gets every file the session's file commands
  touched as the server has it now: made, moved, rewritten, relabelled or deleted on their copy, with the same IDs.
  Someone reconnecting gets the ops they missed, file commands included.
- **`checkpoint NAME`** is shared: a name for a place in the order, known to everyone (`SessionClient.Checkpoints`,
  and in the welcome). Setting a name again moves it.
- **`back NAME`** takes back *your* edits since the checkpoint, as one op; one `redo` puts them all back. Like undo,
  it never takes back someone else's edit and is refused when someone else changed the same thing since.
- **`revert #N`** (N is the op's number in the shared order) takes back one earlier op and keeps the later ones, as a
  new op that `undo` takes back. Your own ops, or anyone's for the owner; refused when a later op changed the same
  thing.
- Outside this lane's files: `kernel/Kettle.Kernel/module.json` lists the new check.

### Job 4: Bards' Netcode API (19 Dec)

Unity Netcode's names and meanings in `modules/Net/Kettle.Net`, enough for what Bards uses. A Unity-style script
goes through the converter and runs on a host and two players over UDP in one process. There is one no-screen check
per part, all on loopback:

| Part | Kettle | Check |
|---|---|---|
| `NetworkManager.Singleton`, `IsHost/IsServer/IsClient/IsListening/IsConnectedClient`, `LocalClientId`, `ConnectedClientsIds` (on players too), `ConnectedClients`, `OnClientConnectedCallback/OnClientDisconnectCallback`, `OnServerStarted/OnClientStarted/…Stopped`, `SpawnManager` (`SpawnedObjects`, `GetPlayerNetworkObject`, `GetLocalPlayerObject`), `StartHost/StartClient/Shutdown/DisconnectClient` | `NetworkManager.cs`: one per runtime, over `NetworkSession` (`session.Manager`); `Singleton` is `Runtime.Current`'s | `netcode-manager` |
| `NetworkObject`: `NetworkObjectId`, `OwnerClientId` (ulong), `IsPlayerObject`, `IsOwnedByServer`, `IsSceneObject`, `Spawn`, `SpawnWithOwnership`, `SpawnAsPlayerObject`, `Despawn`, `ChangeOwnership`, `RemoveOwnership`, `DontDestroyWithOwner`; an Instantiated copy waits for Spawn; behaviours on child objects count | `Components.cs` | `netcode-manager`, `netcode-transform` |
| `NetworkBehaviour`: `OwnerClientId` (now ulong), `NetworkManager`, `IsOwnedByServer`, `OnGainedOwnership/OnLostOwnership/OnOwnershipChanged` | `Components.cs` | `netcode-transform` |
| `[Rpc(SendTo.X, Delivery = RpcDelivery.Unreliable, RequireOwnership = …)]`, `RpcParams` (`Receive.SenderClientId`, `Send.Target`), `RpcTarget` (fixed kinds); every `SendTo` but per-client lists | `Rpc.cs`, and the converter's `NetcodeRpcs.cs` | `netcode-rpc` |
| `NetworkList<T>`, `NetworkListEvent<T>` (Add, Insert, Remove, RemoveAt, Value, Clear), host- or owner-written | `NetworkList.cs` | `netcode-list` |
| `INetworkSerializable`, `BufferSerializer<T>`, `IReaderWriter`, `SerializeValue` (unmanaged values, strings, arrays, nested serializables) | `Serialization.cs` | `netcode-serialize` |
| `NetworkTransform` subclassable: a game's `ClientNetworkTransform` (`OnIsServerAuthoritative() => false`); `AuthorityMode`, `Interpolate`, `CanCommitToTransform`, `Teleport` | `Components.cs` | `netcode-transform` |
| `NetworkSceneManager.LoadScene` (host), `OnSceneEvent` with `SceneEventType` (Load, LoadComplete, LoadEventCompleted with `ClientsThatCompleted`, Synchronize, SynchronizeComplete), a late joiner loading the host's scene first | `NetworkManager.cs`, `NetworkSession.cs` | `netcode-scenes` |

**How [Rpc] works without Unity's IL post-processor.** After its other rewrites, the converter gives each `[Rpc]`
method a first line and its class a receiver:

```csharp
[Rpc(SendTo.Server)]
void RingRpc(int times, RpcParams rpcParams = default)
{
    if (!__RpcSend(__RpcBegin(nameof(RingRpc))?.Arg(times), ref rpcParams)) return;
    ...
}
static void __Rpc_RingRpc(global::Kettle.Net.NetworkBehaviour __self, global::Kettle.Net.NetReader __args, ulong __sender)
{
    global::Kettle.Net.RpcArgs.Arg(__args, out int times);
    ((Bell)__self).RingRpc(times, new global::Kettle.Net.RpcParams { Receive = new global::Kettle.Net.RpcReceiveParams { SenderClientId = __sender } });
}
```

The call goes to its targets, and a player's call goes by way of the host. The host checks `RequireOwnership` and
puts the real sender in. The body runs on the caller at once only when the caller is a target. Calls are found by the
hash of the method's name. Bards' 4 `SendTo.NotMe` calls need nothing special: NotMe means "everyone but the caller",
as in Unity. One RPC a frame costs 5 B a frame.

**The join, Unity's way.** Hello, then Welcome, which names the host's scene. The player loads that scene if it isn't
there, then sends Ready. The host sends the room (objects, poses, variables), then Synced with the client list. Then
OnClientConnectedCallback runs on both sides, and SynchronizeComplete. A player loading a scene holds what arrives
meanwhile and handles it once the scene is there. The wire key is now `kettle-net-3`.

**Changed meanings, for Kettle's own games.** `NetworkBehaviour.OwnerClientId` is a `ulong` now (Unity's type). The
Kettle-style `NetworkObject.ownerClientId` (int) and `netId` are unchanged. `WaitJoined` also waits for the room to
arrive (`Synced`).

**Outside this lane's folders** (named in the commit):
- `modules/Unity/Kettle.Unity.Import`: `NetcodeRpcs.cs` (new) and its call at the end of `ScriptRewriter.Rewrite`.
- A using rule `Unity.Netcode.Components` → `Kettle.Net` (rewrite-rules.json).
- Netcode's NetworkObject and NetworkTransform package components map to Kettle's (UnityConverterUi.cs). No
  check covers this yet: `bards-convert` will, when it runs where Bards is.

## Questions

- **`back` in a session takes back only your own edits.** A whole-room "back to the checkpoint for everyone" would
  undo other people's work without asking. If it's wanted, it should be the owner's, with everyone told first.

- **Spawned objects and a Single network scene load.** NGO moves spawned objects (`destroyWithScene: false`, players
  among them) into the next scene. In Kettle they go with the scene. Bards' way (spawn the heroes on
  LoadEventCompleted, or on connect) works; carrying objects across a load waits for Kettle to move an object between
  scenes.
- **An RPC without a session** runs its body where this machine would be a target. Offline, this machine is the host,
  the owner and everyone, so Server/Owner/Everyone run and NotMe doesn't. Unity logs and does nothing. I chose this
  for a single-player Bards that never hosts. If Bards always hosts, even alone, it makes no difference.
- **Not yet:** `RpcTarget.Single/Group` (per-client target lists), `DeferLocal` (runs at once), overloaded RPCs (only
  the first of a name is networked), `NetworkVariable<T>` of a managed `T` (unmanaged only, as before), `StartServer`
  without a player (it hosts), NetworkManager's own scene component (Kettle's manager is the session's; the converter
  still reports Unity's as left behind).
- **NetworkManager's address and port.** Unity sets these on UnityTransport (`SetConnectionData`). Kettle has
  `NetworkManager.Address`/`Port`/`Transport` (a factory: Steam or UDP), or the session's `Host`/`Join`. The engine
  session's bootstrap rewrite picks one.
