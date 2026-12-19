using Kettle;
using Kettle.Net;

namespace Meadow;

/// <summary>A networked player's count of jumps: the owner tells the host each time its hero jumps (an RPC), the
/// host counts (a network variable) and every machine hears the new count.</summary>
public sealed class NetPlayer : NetworkBehaviour
{
    public NetworkVariable<int> jumps = new();
    Hero hero;
    int told;

    protected override void Awake()
    {
        base.Awake();
        jumps.OnValueChanged += (was, now) => Log.Info($"net: player {OwnerClientId} has jumped {now} time(s)");
    }

    protected override void Start() => hero = GetComponent<Hero>();

    protected override void Update()
    {
        if (!IsOwner || hero == null || hero.jumps == told) return;
        told = hero.jumps;
        ServerRpc(nameof(Jumped));
    }

    void Jumped(NetReader args, int sender) => jumps.Value++;
}
