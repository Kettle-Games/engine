using System.Numerics;
using Kettle.Net;
using Kettle.Physics;

namespace Kettle.Checks;

/// <summary>Reads, in its LateUpdate ahead of most scripts' (as Bards' Horse does at -90), how far another player's
/// copy is from where that player put it.</summary>
[Order(-90)]
public sealed class FollowerReader : Behaviour
{
    [LiveOnly] public Transform follower;
    [LiveOnly] public Vector3 target;
    [LiveOnly] public bool reading;
    [LiveOnly] public float worst;

    protected override void LateUpdate()
    {
        if (reading && follower != null) worst = MathF.Max(worst, Vector3.Distance(follower.position, target));
    }
}

/// <summary>Another player's copy still has its Rigidbody, which still simulates (as in Unity, without a
/// NetworkRigidbody): pushed out of what it overlaps, or falling, between frames. Its NetworkTransform puts it back
/// in Update, so scripts' LateUpdates (Bards places a ridden horse under the rider's copy there) never see it pushed
/// off: the host's view of a ridden horse swayed a third of a metre sideways while it was put back in LateUpdate.</summary>
static class NetFollowerPhysicsChecks
{
    const string Yard = """
    {"kettle": "scene", "version": 2, "name": "Yard", "objects": [
      {"$id": "7961726400000001", "name": "Ground", "components": [
        {"$type": "Transform", "$id": "7961726401000001", "localPosition": [0, -0.5, 0]},
        {"$type": "Collider", "$id": "7961726401000002", "size": [40, 1, 40]}
      ]},
      {"$id": "7961726400000002", "name": "Saddle", "components": [
        {"$type": "Transform", "$id": "7961726401000003", "localPosition": [0, 1, 0]},
        {"$type": "Collider", "$id": "7961726401000004", "size": [2, 1, 2]}
      ]},
      {"$id": "7961726400000003", "name": "Reader", "components": [
        {"$type": "Transform", "$id": "7961726401000005"}
      ]}
    ]}
    """;

    const string Rider = """
    {"kettle": "scene", "version": 2, "name": "Rider", "objects": [
      {"$id": "7269646500000001", "name": "Rider", "components": [
        {"$type": "Transform", "$id": "7269646501000001"},
        {"$type": "NetworkObject", "$id": "7269646501000002"},
        {"$type": "NetworkTransform", "$id": "7269646501000003"},
        {"$type": "Collider", "$id": "7269646501000004", "size": [0.5, 1.5, 0.5]},
        {"$type": "Rigidbody", "$id": "7269646501000005"}
      ]}
    ]}
    """;

    [Check("net-follower-physics", Order = 76)]
    static void FollowerPhysics()
    {
        var machines = new (Runtime r, NetworkSession net, PhysicsSystem physics)[2];
        for (int i = 0; i < 2; i++)
        {
            var r = new Runtime { Deterministic = true };
            var physics = PhysicsModule.Register(r);
            var net = NetModule.Register(r);
            r.Types.Register<FollowerReader>();
            r.Load(SceneFormat.Read(Yard, "yard"), "yard");
            net.Prefabs = p => p == "rider" ? SceneFormat.Read(Rider, "rider") : null;
            net.PlayerPrefab = "rider";
            net.PlayerStart = new Vector3(5, 0.75f, 5);
            machines[i] = (r, net, physics);
        }
        var host = machines[0].net;
        var player = machines[1].net;
        void Frame() { foreach (var m in machines) m.r.Step(); Thread.Sleep(15); }
        bool Until(Func<bool> done, int frames = 600)
        {
            for (int f = 0; f < frames && !done(); f++) Frame();
            return done();
        }
        try
        {
            Expect.That(host.Host(0, "127.0.0.1"), "hosts: " + host.Ended);
            Expect.That(player.Join("127.0.0.1", host.Port), "player joins");
            Expect.That(Until(() => player.IsConnected && host.Objects.Count == 2 && player.Objects.Count == 2), "both see both riders: " + player.Describe());
            var mine = NetChecks.Own(player);
            var copy = host.Objects[mine.netId];
            Expect.That(!copy.IsOwner, "the host's copy of the player's rider is another player's");

            // the player sits its rider in the saddle, half inside it, held there (kinematic, as Bards' HorseController
            // holds the body); then it rides along, the copy on the host overlapping the saddle the whole way
            var body = mine.GetComponent<Rigidbody>();
            body.isKinematic = true;
            var reader = machines[0].r.ActiveScene.Find("Reader").AddComponent<FollowerReader>();
            reader.follower = copy.transform;
            var seat = new Vector3(0.3f, 1.4f, -0.6f);
            mine.transform.position = seat;
            Expect.That(Until(() => Vector3.Distance(copy.transform.position, seat) < 1e-4f, 120), $"the copy reaches the saddle ({copy.transform.position} for {seat})");
            Expect.That(!copy.GetComponent<Rigidbody>().isKinematic, "the copy's Rigidbody is its own, still dynamic");

            // standing in the saddle a second, then riding across it
            reader.target = seat;
            reader.reading = true;
            for (int f = 0; f < 60; f++) Frame();
            float standing = reader.worst;
            reader.reading = false;
            reader.worst = 0;
            for (int f = 0; f < 90; f++)
            {
                mine.transform.position = seat + new Vector3(0, 0, f * 0.015f);
                Frame();
            }
            var end = mine.transform.position;
            Expect.That(Until(() => Vector3.Distance(copy.transform.position, end) < 1e-4f, 120), "the copy reaches where the ride stopped");
            reader.target = end;
            reader.reading = true;
            for (int f = 0; f < 60; f++) Frame();
            float stopped = reader.worst;
            Note.Add($"another player's copy, half inside a collider, seen from scripts' LateUpdate: at most {standing * 1000:F2} mm off standing, {stopped * 1000:F2} mm after riding on");
            Expect.That(standing < 1e-3f, $"standing in the saddle, scripts see the copy where its player put it ({standing:F4} m off)");
            Expect.That(stopped < 1e-3f, $"and where the ride stopped ({stopped:F4} m off)");
        }
        finally
        {
            player.Shutdown();
            host.Shutdown();
            foreach (var m in machines) m.physics.Dispose();
        }
    }
}
