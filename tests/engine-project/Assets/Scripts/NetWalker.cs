using Unity.Netcode;
using UnityEngine;

/// <summary>A networked player for the engine's own net check: the owner walks it round a circle and writes the position
/// to an owner-writable NetworkVariable everyone applies; on spawn the owner says hello to the server (ServerRpc), which
/// counts it and tells every client (ClientRpc).</summary>
public class NetWalker : NetworkBehaviour
{
    public float radius = 1f;
    public float speed = 1f;

    readonly NetworkVariable<Vector3> position = new NetworkVariable<Vector3>(default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    readonly NetworkVariable<int> greetings = new NetworkVariable<int>();

    public override void OnNetworkSpawn()
    {
        Debug.Log($"[net-test] player {OwnerClientId} spawned ({(IsOwner ? "mine" : "remote")})");
        if (IsOwner) HelloServerRpc(OwnerClientId);
    }

    [ServerRpc]
    void HelloServerRpc(ulong from)
    {
        greetings.Value++;
        HelloClientRpc(from);
    }

    [ClientRpc]
    void HelloClientRpc(ulong from) => Debug.Log($"[net-test] hello from player {from}");

    void Update()
    {
        if (!IsSpawned) return;
        if (IsOwner)
        {
            float a = Time.time * speed + OwnerClientId * 2.1f;
            position.Value = new Vector3(OwnerClientId * 3f - 1.5f + Mathf.Cos(a) * radius, 0.5f, -2f + Mathf.Sin(a) * radius);   // in front of the cubes
        }
        transform.position = position.Value;
    }
}
