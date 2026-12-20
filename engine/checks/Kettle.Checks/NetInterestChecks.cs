using System.Numerics;
using Kettle.Net;

namespace Kettle.Checks;

/// <summary>Interest: a host-moved creature costs another player its full pose rate only near that player's own, a few
/// poses a second further off, and nothing out of range, while that player's copy still glides and still ends exactly
/// where it stops.</summary>
static class NetInterestChecks
{
    const string Wild = """
    {"kettle": "scene", "version": 2, "name": "Wild", "objects": [
      {"$id": "77696c6400000001", "name": "Critter", "components": [
        {"$type": "Transform", "$id": "77696c6401000001"},
        {"$type": "NetworkObject", "$id": "77696c6401000002"},
        {"$type": "NetworkTransform", "$id": "77696c6401000003", "ownerAuthority": false}
      ]}
    ]}
    """;

    const string Walker = """
    {"kettle": "scene", "version": 2, "name": "Walker", "objects": [
      {"$id": "77616c6b00000001", "name": "Walker", "components": [
        {"$type": "Transform", "$id": "77616c6b01000001"},
        {"$type": "NetworkObject", "$id": "77616c6b01000002"},
        {"$type": "NetworkTransform", "$id": "77616c6b01000003"}
      ]}
    ]}
    """;

    [Check("net-interest", Order = 75)]
    static void Interest()
    {
        var machines = new (Runtime r, NetworkSession net)[2];
        for (int i = 0; i < 2; i++)
        {
            var r = new Runtime { Deterministic = true };
            var net = NetModule.Register(r);
            r.Load(SceneFormat.Read(Wild, "wild"), "wild");
            net.Prefabs = p => p == "walker" ? SceneFormat.Read(Walker, "walker") : null;
            net.PlayerPrefab = "walker";
            net.PlayerStart = Vector3.Zero;
            machines[i] = (r, net);
        }
        var host = machines[0].net;
        var player = machines[1].net;
        NetworkTransform Critter(int m) => machines[m].r.ActiveScene.Find("Critter").GetComponent<NetworkTransform>();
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
            Expect.That(Until(() => player.IsConnected && player.Objects.Count == 3), "the player sees the critter and both walkers: " + player.Describe());
            var hostCritter = Critter(0);
            var seen = Critter(1);
            Vector3 mine = NetChecks.Own(player).transform.position;

            // the host walks the critter at 4 m/s, a second at a time, round a 3 m circle near a spot at some distance
            // from the player's walker; the player's bytes received tell how many poses came, its copy how it moved
            const float Speed = 4;
            (double bytesPerSecond, float worstStep, int stalls) Walk(float distance)
            {
                var centre = mine + new Vector3(distance, 0, 0);
                hostCritter.Teleport(centre + new Vector3(3, 0, 0), Quaternion.Identity, Vector3.One);
                Until(() => Vector3.Distance(seen.transform.position, centre + new Vector3(3, 0, 0)) < 0.01f, 120);
                for (int f = 0; f < 20; f++) Frame();   // settled: the teleport's pose and the clock are past
                long before = player.BytesReceived;
                double start = machines[1].r.Seconds;
                float angle = 0, worst = 0;
                int stalls = 0;
                Vector3 last = seen.transform.position;
                for (int f = 0; f < 90; f++)
                {
                    angle += Speed / 3 / 60f;
                    hostCritter.transform.position = centre + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * 3;
                    hostCritter.transform.rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -angle);
                    Frame();
                    var p = seen.transform.position;
                    float step = Vector3.Distance(p, last);
                    if (f >= 30) { worst = MathF.Max(worst, step); if (step < Speed / 60f * 0.3f) stalls++; }   // from half a second in
                    last = p;
                }
                double seconds = machines[1].r.Seconds - start;
                return ((player.BytesReceived - before) / seconds, worst, stalls);
            }

            // a moving pose's rotation goes in 32 bits: within a quarter of a degree, any way round
            var rng = new Random(5);
            double worstAngle = 0;
            for (int i = 0; i < 2000; i++)
            {
                var q = Quaternion.Normalize(new Quaternion(rng.NextSingle() * 2 - 1, rng.NextSingle() * 2 - 1, rng.NextSingle() * 2 - 1, rng.NextSingle() * 2 - 1));
                var back = NetworkSession.UnpackRotation(NetworkSession.PackRotation(q));
                worstAngle = Math.Max(worstAngle, 2 * Math.Acos(Math.Min(1, Math.Abs(Quaternion.Dot(q, back)))) * 180 / Math.PI);
            }
            Note.Add($"rotations in 32 bits: at most {worstAngle:F3}° off");
            Expect.That(worstAngle < 0.25, $"a packed rotation is within a quarter of a degree ({worstAngle:F3}°)");

            var near = Walk(20);
            var far = Walk(120);
            var beyond = Walk(400);
            Note.Add($"bytes to the player while the critter walks: {near.bytesPerSecond:F0} B/s 20 m off, {far.bytesPerSecond:F0} B/s 120 m off, {beyond.bytesPerSecond:F0} B/s 400 m off");
            Note.Add($"the player's copy, biggest step in a frame: {near.worstStep:F3} m near, {far.worstStep:F3} m far (a frame's walk is {Speed / 60:F3} m); frames it stood still while walking: {near.stalls} near, {far.stalls} far");
            Expect.That(near.bytesPerSecond > 600, $"near: every pose ({near.bytesPerSecond:F0} B/s)");
            Expect.That(far.bytesPerSecond > 80 && far.bytesPerSecond < near.bytesPerSecond / 3, $"far: a few poses a second ({far.bytesPerSecond:F0} B/s against {near.bytesPerSecond:F0} near)");
            Expect.That(beyond.bytesPerSecond < 60, $"out of range: no poses ({beyond.bytesPerSecond:F0} B/s, the clock's)");
            float frameWalk = Speed / 60f;
            Expect.That(near.worstStep < frameWalk * 1.6f, $"near, the copy glides ({near.worstStep:F3} m)");
            Expect.That(far.worstStep < frameWalk * 1.6f, $"far, at a few poses a second, the copy still glides ({far.worstStep:F3} m)");
            Expect.That(near.stalls <= 2 && far.stalls <= 2, $"and never waits for the next pose ({near.stalls} frames still near, {far.stalls} far, of 60)");

            // out of range it stops: where it stopped still reaches the player, exactly
            var stop = hostCritter.transform.position;
            Expect.That(Until(() => seen.transform.position == stop, 120), $"out of range, the stop arrives exactly ({seen.transform.position} for {stop})");

            // and coming back near, the copy is where the host's is
            hostCritter.Teleport(mine + new Vector3(5, 0, 0), Quaternion.Identity, Vector3.One);
            Expect.That(Until(() => seen.transform.position == mine + new Vector3(5, 0, 0), 120), "back near, it's where the host put it");
        }
        finally
        {
            player.Shutdown();
            host.Shutdown();
        }
    }
}
