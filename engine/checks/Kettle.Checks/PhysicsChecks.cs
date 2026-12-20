using System.Numerics;
using Kettle.Physics;
using Phys = Kettle.Physics.Physics;

namespace Kettle.Checks;

/// <summary>Milestone 8: Jolt behind Collider and Rigidbody. A ball dropped on a ramp rolls down and rests on the
/// ground, the same every run; queries see the ground; a command moves a static collider.</summary>
static class PhysicsChecks
{
    const string RampScene = """
    {"kettle": "scene", "version": 2, "name": "ramp", "objects": [
      {"$id": "7068790000000001", "name": "Ground", "components": [
        {"$type": "Transform", "$id": "7068790100000001", "localPosition": [0, -0.5, 0]},
        {"$type": "Collider", "$id": "7068790100000002", "size": [40, 1, 40]}
      ]},
      {"$id": "7068790000000002", "name": "Ramp", "components": [
        {"$type": "Transform", "$id": "7068790100000003", "localPosition": [0, 1, 0], "localRotation": [0, 0, 20]},
        {"$type": "Collider", "$id": "7068790100000004", "size": [6, 0.2, 2]}
      ]},
      {"$id": "7068790000000003", "name": "Ball", "components": [
        {"$type": "Transform", "$id": "7068790100000005", "localPosition": [2, 3, 0]},
        {"$type": "Collider", "$id": "7068790100000006", "shape": "sphere"},
        {"$type": "Rigidbody", "$id": "7068790100000007", "mass": 2}
      ]},
      {"$id": "7068790000000004", "name": "Post", "components": [
        {"$type": "Transform", "$id": "7068790100000008", "localPosition": [10, 1, 10]},
        {"$type": "Collider", "$id": "7068790100000009", "shape": "capsule", "size": [0.5, 2, 0.5]}
      ]}
    ]}
    """;

    sealed record Run(Vector3 Position, Quaternion Rotation, float MaxSpin, float MinY, Runtime Runtime, LiveScene Scene, PhysicsSystem Physics);

    static Run Roll(int frames)
    {
        var r = new Runtime { Deterministic = true };
        var physics = PhysicsModule.Register(r);
        var s = r.Load(SceneFormat.Read(RampScene, "ramp"), "ramp");
        var ball = s.Find("Ball");
        var rb = ball.GetComponent<Rigidbody>();
        float spin = 0, minY = float.MaxValue;
        for (int i = 0; i < frames; i++)
        {
            r.Tick(0);
            spin = MathF.Max(spin, rb.angularVelocity.Length());
            minY = MathF.Min(minY, ball.transform.position.Y);
        }
        return new Run(ball.transform.position, ball.transform.rotation, spin, minY, r, s, physics);
    }

    /// <summary>A script switches a body between kinematic and dynamic (Rigidbody.isKinematic, a plain field) and the
    /// body follows: Bards' horse is kinematic on a client until that client's player rides it.</summary>
    [Check("physics-kinematic-switch", Order = 65)]
    static void KinematicSwitch()
    {
        var r = new Runtime { Deterministic = true };
        using var physics = PhysicsModule.Register(r);
        var s = r.Load(SceneFormat.Read(RampScene, "ramp"), "ramp");
        var ball = s.Find("Ball");
        var rb = ball.GetComponent<Rigidbody>();
        ball.transform.position = new Vector3(-10, 3, 0);   // clear of the ramp: over the ground
        rb.isKinematic = true;
        for (int i = 0; i < 30; i++) r.Tick(0);
        Expect.That(MathF.Abs(ball.transform.position.Y - 3) < 1e-4f, $"made kinematic, it stays up: y {ball.transform.position.Y:F3}");
        rb.isKinematic = false;
        for (int i = 0; i < 2; i++) r.Tick(0);
        rb.linearVelocity = new Vector3(4, 0, 0);   // a script drives it, as the horse's rider does
        for (int i = 0; i < 30; i++) r.Tick(0);
        var p = ball.transform.position;
        Expect.That(p.Y < 2.5f && p.X > -9, $"made dynamic again, it falls and goes where it's pushed: {p}");
        for (int i = 0; i < 120; i++) r.Tick(0);
        rb.isKinematic = true;
        for (int i = 0; i < 2; i++) r.Tick(0);
        var held = ball.transform.position;
        ball.transform.position = held + new Vector3(0, 2, 0);
        for (int i = 0; i < 30; i++) r.Tick(0);
        Expect.That(Vector3.Distance(ball.transform.position, held + new Vector3(0, 2, 0)) < 1e-3f, $"kinematic once more, it stays where a script puts it: {ball.transform.position} (put at {held + new Vector3(0, 2, 0)})");
        Note.Add($"kinematic → dynamic → kinematic by script: held, fell to y {p.Y:F2} pushed +x, held again");
    }

    [Check("physics-ball", Order = 65)]
    static void Ball()
    {
        var a = Roll(300);
        try
        {
            var p = a.Position;
            Expect.That(p.X < -3, $"the ball rolled down the ramp toward -x and on: x {p.X:F2}");
            Expect.That(MathF.Abs(p.Y - 0.5f) < 0.02f, $"it rests on the ground (radius 0.5): y {p.Y:F3}");
            Expect.That(a.MinY > 0.45f, $"it never sank into the ground: lowest {a.MinY:F3}");
            Expect.That(a.MaxSpin > 2, $"it rolled rather than slid: spin up to {a.MaxSpin:F1} rad/s");
            Expect.That(Quaternion.Dot(a.Rotation, Quaternion.Identity) is < 0.99f and > -0.99f, "its rotation changed (written back to the transform)");

            // the same every run
            var b = Roll(300);
            Expect.Equal(p, b.Position, "a second run ends in the same place, bit for bit");
            b.Physics.Dispose();
            a.Physics.Sync();   // queries go to the last world synced or stepped

            // queries see the ground and the ramp
            Expect.That(Phys.Raycast(new Vector3(8, 10, 8), -Vector3.UnitY, out var hit, 100), "a ray down hits the ground");
            Expect.That(MathF.Abs(hit.point.Y) < 1e-4f && hit.normal.Y > 0.999f && hit.collider.name == "Ground" && MathF.Abs(hit.distance - 10) < 1e-3f,
                $"…at y 0, facing up, 10 m down: {hit.point}, {hit.normal}, {hit.collider?.name}, {hit.distance}");
            Expect.That(Phys.Raycast(new Vector3(0, 10, 0), -Vector3.UnitY, out hit) && hit.collider.name == "Ramp", "over the ramp it hits the ramp: " + hit.collider?.name);
            Expect.That(!Phys.Raycast(new Vector3(0, 10, 0), Vector3.UnitY, 100), "a ray up hits nothing");
            Expect.That(Phys.Raycast(new Vector3(10, 1, 0), Vector3.UnitZ, out hit) && hit.collider.name == "Post" && MathF.Abs(hit.distance - 9.75f) < 2e-3f,
                $"a sideways ray hits the capsule post at its radius: {hit.collider?.name} {hit.distance}");
            Expect.That(Phys.SphereCast(new Vector3(8, 10, 8), 0.5f, -Vector3.UnitY, out hit, 100) && MathF.Abs(hit.distance - 9.5f) < 2e-3f, "a sphere cast stops a radius above the ground: " + hit.distance);
            Expect.That(Phys.CheckSphere(new Vector3(0, 0, 5), 0.1f) && !Phys.CheckSphere(new Vector3(0, 3, 5), 0.5f), "overlap tests");

            // a command moves the post: its static body follows
            var post = a.Scene.Find("Post");
            a.Scene.Write(post.transform, "localPosition", Value.Vector(10, 1, 20), notify: true);
            Expect.That(Phys.Raycast(new Vector3(10, 1, 0), Vector3.UnitZ, out hit) && MathF.Abs(hit.distance - 19.75f) < 2e-3f, "the moved post is hit where it is now: " + hit.distance);
            Expect.That(!Phys.Raycast(new Vector3(10, 1, 0), Vector3.UnitZ, out hit, 15), "…and not where it was");

            // disabling the ramp's collider removes it
            a.Scene.Find("Ramp").GetComponent<Collider>().enabled = false;
            Expect.That(Phys.Raycast(new Vector3(0, 10, 0), -Vector3.UnitY, out hit) && hit.collider.name == "Ground", "a disabled collider isn't hit: " + hit.collider?.name);

            // Unity's NonAlloc queries: every collider, each once
            var hits = new RaycastHit[8];
            int n = Phys.RaycastNonAlloc(new Vector3(10, 10, 20), -Vector3.UnitY, hits, 100);
            string names = string.Join(",", hits.Take(n).Select(h => h.collider.name).Order());
            Expect.Equal("Ground,Post", names, "RaycastNonAlloc through the post to the ground");
            n = Phys.SphereCastNonAlloc(new Vector3(10, 10, 20), 0.2f, -Vector3.UnitY, hits, 100);
            Expect.Equal("Ground,Post", string.Join(",", hits.Take(n).Select(h => h.collider.name).Order()), "SphereCastNonAlloc");
            var overlaps = new Collider[8];
            n = Phys.OverlapBoxNonAlloc(new Vector3(10, 1, 20), new Vector3(1, 1.5f, 1), overlaps, Quaternion.Identity);
            Expect.Equal("Ground,Post", string.Join(",", overlaps.Take(n).Select(c => c.name).Order()), "OverlapBoxNonAlloc");
            n = Phys.OverlapSphereNonAlloc(new Vector3(8, 0, 8), 0.1f, overlaps);
            Expect.That(n == 1 && overlaps[0].name == "Ground", "OverlapSphereNonAlloc");
            var postBounds = post.GetComponent<Collider>().bounds;
            Expect.That(Vector3.Distance(postBounds.center, new Vector3(10, 1, 20)) < 1e-3f, $"a collider's world bounds: {postBounds}");

            // layers: Ignore Raycast is left out by default, masks pick layers
            post.layer = 2;
            Expect.That(!Phys.Raycast(new Vector3(10, 1, 0), Vector3.UnitZ, 100), "a post on Ignore Raycast isn't hit by default");
            Expect.That(Phys.Raycast(new Vector3(10, 1, 0), Vector3.UnitZ, 100, Phys.AllLayers), "…but is with every layer");
            post.layer = 8;
            a.Runtime.Tick(0);
            Expect.That(Phys.Raycast(new Vector3(10, 1, 0), Vector3.UnitZ, 100, 1 << 8) && !Phys.Raycast(new Vector3(10, 1, 0), Vector3.UnitZ, 100, 1 << 9), "a mask picks layer 8");
            Expect.That(!Phys.Raycast(new Vector3(10, 10, 20), -Vector3.UnitY, out hit, 100, new LayerMask(1 << 0)) || hit.collider.name == "Ground", "a LayerMask of Default passes over the post");
            post.layer = 0;

            // teleporting the ball by its transform
            var ball = a.Scene.Find("Ball");
            ball.transform.position = new Vector3(5, 3, 5);
            ball.GetComponent<Rigidbody>().linearVelocity = Vector3.Zero;
            ball.GetComponent<Rigidbody>().angularVelocity = Vector3.Zero;
            for (int i = 0; i < 120; i++) a.Runtime.Tick(0);
            var q = ball.transform.position;
            Expect.That(MathF.Abs(q.X - 5) < 0.05f && MathF.Abs(q.Z - 5) < 0.05f && MathF.Abs(q.Y - 0.5f) < 0.02f, "moving the transform teleports the body; it falls and rests there: " + q);

            // Unity's Rigidbody.position and rotation: set, the body and its transform are there at once
            var rb = ball.GetComponent<Rigidbody>();
            rb.position = new Vector3(6, 0.5f, 5);
            rb.rotation = Quaternion.Euler(0, 90, 0);
            Expect.That(Vector3.Distance(rb.position, new Vector3(6, 0.5f, 5)) < 1e-4f && Vector3.Distance(ball.transform.position, rb.position) < 1e-4f
                        && MathF.Abs(Quaternion.Dot(rb.rotation, Quaternion.Euler(0, 90, 0))) > 0.9999f, $"Rigidbody.position and rotation: {rb.position}");
            for (int i = 0; i < 60; i++) a.Runtime.Tick(0);

            // triggers: zones that nothing collides with, seen by queries that ask (Unity's default does)
            var zone = a.Scene.Spawn("Zone");
            zone.transform.position = new Vector3(15, 1, -15);
            var zc = zone.AddComponent<Collider>();
            zc.size = new Vector3(4, 2, 4);
            zc.isTrigger = true;
            var drop = a.Scene.Spawn("Drop");
            drop.transform.position = new Vector3(15, 4, -15);
            drop.AddComponent<Collider>().shape = ColliderShape.Sphere;
            drop.AddComponent<Rigidbody>();
            var cart = a.Scene.Spawn("Cart");
            cart.transform.position = new Vector3(-15, 0.5f, -15);
            cart.AddComponent<Collider>();
            var reach = cart.AddComponent<Collider>();
            reach.shape = ColliderShape.Sphere; reach.size = new Vector3(4); reach.isTrigger = true;
            cart.AddComponent<Rigidbody>().isKinematic = true;
            a.Runtime.Tick(0);
            Expect.That(Phys.Raycast(new Vector3(15, 2.5f, -15), -Vector3.UnitY, out hit, 100) && hit.collider == zc && hit.collider.isTrigger, "a ray hits a trigger by default (as in Unity): " + hit.collider?.name);
            Expect.That(Phys.Raycast(new Vector3(15, 2.5f, -15), -Vector3.UnitY, out hit, 100, Phys.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) && hit.collider.name == "Ground", "…and passes through it when told to ignore triggers");
            Phys.queriesHitTriggers = false;
            Expect.That(Phys.Raycast(new Vector3(15, 2.5f, -15), -Vector3.UnitY, out hit, 100) && hit.collider.name == "Ground", "…or when queriesHitTriggers is off");
            Phys.queriesHitTriggers = true;
            for (int i = 0; i < 120; i++) a.Runtime.Tick(0);
            Expect.That(MathF.Abs(drop.transform.position.Y - 0.5f) < 0.02f, "a ball falls through the trigger to the ground: " + drop.transform.position.Y);
            cart.transform.position = new Vector3(-15, 0.5f, -10);
            a.Runtime.Tick(0);
            n = Phys.OverlapSphereNonAlloc(new Vector3(-13.5f, 0.5f, -10), 0.1f, overlaps, Phys.AllLayers, QueryTriggerInteraction.Collide);
            Expect.That(n == 1 && overlaps[0] == reach, "a trigger beside a solid on a moving body goes with it");
            n = Phys.OverlapSphereNonAlloc(new Vector3(-13.5f, 0.5f, -10), 0.1f, overlaps, Phys.AllLayers, QueryTriggerInteraction.Ignore);
            Expect.Equal(0, n, "…and only the trigger is out there");
            // nearest points; frozen axes; a body that touches nothing
            Expect.That(Vector3.Distance(zc.ClosestPoint(new Vector3(15, 5, -15)), new Vector3(15, 2, -15)) < 1e-4f && zc.ClosestPoint(new Vector3(16, 1, -14)) == new Vector3(16, 1, -14), "a box's closest point: on its top from above, itself inside");
            var dc = drop.GetComponent<Collider>();
            Expect.That(Vector3.Distance(dc.ClosestPoint(drop.transform.position + new Vector3(3, 0, 0)), drop.transform.position + new Vector3(0.5f, 0, 0)) < 1e-3f, "a sphere's closest point");
            var drb = drop.GetComponent<Rigidbody>();
            drb.constraints = RigidbodyConstraints.FreezePositionY;
            drb.position = new Vector3(15, 3, -15);
            for (int i = 0; i < 60; i++) a.Runtime.Tick(0);
            Expect.That(MathF.Abs(drop.transform.position.Y - 3) < 1e-3f, "frozen along Y it hangs where it was put: " + drop.transform.position.Y);
            drb.constraints = RigidbodyConstraints.None;
            drb.detectCollisions = false;
            for (int i = 0; i < 90; i++) a.Runtime.Tick(0);
            Expect.That(drop.transform.position.Y < -1, "with detectCollisions off it falls through the ground: " + drop.transform.position.Y);
            drb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            Expect.That(drb.continuous && drb.collisionDetectionMode == CollisionDetectionMode.ContinuousSpeculative, "a continuous mode sweeps the body");
            a.Scene.Destroy(zone); a.Scene.Destroy(drop); a.Scene.Destroy(cart);
            a.Runtime.Tick(0);

            // Unity's typed colliders: the shape is fixed, sizes read as Unity names them
            var orb = a.Scene.Spawn("Typed Ball");
            orb.transform.position = new Vector3(15, 3, 15);
            var sc = orb.AddComponent<SphereCollider>();
            sc.radius = 1.5f;
            var pole = a.Scene.Spawn("Typed Pole");
            pole.transform.position = new Vector3(-15, 3, 15);
            var cc = pole.AddComponent<CapsuleCollider>();
            cc.radius = 0.25f; cc.height = 4;
            var crate = a.Scene.Spawn("Typed Crate");
            crate.transform.position = new Vector3(0, 3, 15);
            var bc = crate.AddComponent<BoxCollider>();
            bc.size = new Vector3(2, 2, 2);
            a.Runtime.Tick(0);
            Expect.That(Phys.Raycast(new Vector3(15, 10, 15), -Vector3.UnitY, out hit, 100) && hit.collider == sc && MathF.Abs(hit.point.Y - 4.5f) < 0.01f,
                $"a SphereCollider of radius 1.5 is hit 1.5 above its centre ({hit.point.Y})");
            Expect.That(Phys.Raycast(new Vector3(-15, 10, 15), -Vector3.UnitY, out hit, 100) && hit.collider == cc && MathF.Abs(hit.point.Y - 5) < 0.01f,
                $"a CapsuleCollider of height 4 is hit 2 above its centre ({hit.point.Y})");
            static string Kind(Collider c) => c switch { BoxCollider b => "box " + b.size.X, CapsuleCollider k => "capsule " + k.height, SphereCollider s => "sphere " + s.radius, _ => "other" };
            Expect.That(Kind(bc) == "box 2" && Kind(cc) == "capsule 4" && Kind(sc) == "sphere 1.5" && Kind(a.Scene.Find("Ground").GetComponent<Collider>()) == "other",
                "typed colliders match by type, a plain Collider matches none");
            // a capsule lying along Z (Unity's direction 2, Bards' horse): long along Z, thin from above
            var log = a.Scene.Spawn("Lying Log");
            log.transform.position = new Vector3(-15, 3, 25);
            var lc = log.AddComponent<CapsuleCollider>();
            lc.radius = 0.25f; lc.height = 4; lc.direction = 2;
            a.Runtime.Tick(0);
            Expect.That(Phys.Raycast(new Vector3(-15, 10, 25), -Vector3.UnitY, out hit, 100) && hit.collider == lc && MathF.Abs(hit.point.Y - 3.25f) < 0.01f,
                $"a capsule along Z is hit its radius above its centre from above ({hit.point.Y})");
            Expect.That(Phys.Raycast(new Vector3(-15, 3, 40), -Vector3.UnitZ, out hit, 100) && hit.collider == lc && MathF.Abs(hit.point.Z - 27) < 0.01f,
                $"and half its height along Z ({hit.point.Z})");
            Expect.That(MathF.Abs(lc.bounds.size.Z - 4) < 0.01f && MathF.Abs(lc.bounds.size.Y - 0.5f) < 0.01f, $"its bounds lie along Z ({lc.bounds.size})");
            Expect.That(Vector3.Distance(lc.ClosestPoint(new Vector3(-15, 3, 35)), new Vector3(-15, 3, 27)) < 0.01f, "its closest point is at its Z end");
            // Unity's compound bodies: a rigidbody whose collider is on an object under it (Bards' player: the body on
            // "Player View", its box on "Capsule Body") falls as one body and lands on its child's box
            var walker = a.Scene.Spawn("Walker");
            walker.transform.position = new Vector3(-8, 4, -12);
            var walkerBody = walker.AddComponent<Rigidbody>();
            var shell = a.Scene.Spawn("Shell");
            shell.transform.SetParent(walker.transform, false);
            shell.transform.localPosition = new Vector3(0, 1, 0);
            var shellBox = shell.AddComponent<BoxCollider>();
            shellBox.size = new Vector3(1, 2, 1);
            for (int i = 0; i < 150; i++) a.Runtime.Tick(0);
            Expect.That(MathF.Abs(walker.transform.position.Y) < 0.05f && MathF.Abs(shell.transform.position.Y - 1) < 0.05f,
                $"a body with its box on a child falls and stands on that box ({walker.transform.position.Y:F3})");
            Expect.That(Phys.Raycast(new Vector3(-8, 10, -12), -Vector3.UnitY, out hit, 100) && hit.collider == shellBox && hit.rigidbody == walkerBody,
                $"a ray hits the child's box, attached to the parent's body ({hit.collider?.name}, {hit.rigidbody?.name})");
            walkerBody.linearVelocity = new Vector3(2, 0, 0);
            for (int i = 0; i < 30; i++) a.Runtime.Tick(0);
            Expect.That(walker.transform.position.X > -7.9f, $"its velocity moves it against the ground's friction ({walker.transform.position.X:F2})");
            // a child's trigger switched on and off (Bards' hitch points, only there while hitching): it joins the body, then leaves it
            var tag = a.Scene.Spawn("Tag");
            tag.transform.SetParent(walker.transform, false);
            tag.transform.localPosition = new Vector3(0, 1, -2);
            var tagZone = tag.AddComponent<SphereCollider>();
            tagZone.isTrigger = true;
            tagZone.radius = 0.5f;
            tagZone.enabled = false;
            a.Runtime.Tick(0);
            var tagAt = tag.transform.position;
            var near = new Collider[8];
            bool Tagged() { int n = Phys.OverlapSphereNonAlloc(tagAt, 0.2f, near, Phys.AllLayers, QueryTriggerInteraction.Collide); for (int i = 0; i < n; i++) if (near[i] == tagZone) return true; return false; }
            Expect.That(!Tagged(), "a child's switched-off trigger isn't found");
            tagZone.enabled = true; a.Runtime.Tick(0);
            Expect.That(Tagged(), "switched on, it is");
            tagZone.enabled = false; a.Runtime.Tick(0);
            Expect.That(!Tagged(), "switched off again, it isn't (the body lets it go)");
            a.Scene.Destroy(walker);
            a.Scene.Destroy(orb); a.Scene.Destroy(pole); a.Scene.Destroy(crate); a.Scene.Destroy(log);
            a.Runtime.Tick(0);

            // mesh colliders: a deck made in code (Unity's winding), solid from above, open from below
            var deckMesh = new Kettle.Render.Mesh
            {
                vertices = [new(-2, 0, -2), new(-2, 0, 2), new(2, 0, 2), new(2, 0, -2)],
                triangles = [0, 1, 2, 0, 2, 3],
            };
            var deck = a.Scene.Spawn("Deck");
            deck.transform.position = new Vector3(0, 3, 15);
            var mc = deck.AddComponent<MeshCollider>();
            mc.sharedMesh = deckMesh;
            a.Runtime.Tick(0);
            Expect.That(Phys.Raycast(new Vector3(0.5f, 10, 15.5f), -Vector3.UnitY, out hit, 100) && hit.collider == mc && MathF.Abs(hit.point.Y - 3) < 1e-3f,
                $"a ray from above hits the mesh's surface ({hit.point.Y})");
            Expect.That(!Phys.Raycast(new Vector3(0.5f, 2, 15.5f), Vector3.UnitY, out hit, 5), "a ray from below passes through its back: " + hit.collider?.name);
            Expect.That(Vector3.Distance(mc.bounds.min, new Vector3(-2, 3, 13)) < 1e-4f && Vector3.Distance(mc.bounds.max, new Vector3(2, 3, 17)) < 1e-4f, $"its bounds: {mc.bounds.min}..{mc.bounds.max}");
            var pebble = a.Scene.Spawn("Pebble");
            pebble.transform.position = new Vector3(0.3f, 5, 15.2f);
            pebble.AddComponent<SphereCollider>().radius = 0.25f;
            pebble.AddComponent<Rigidbody>();
            for (int i = 0; i < 120; i++) a.Runtime.Tick(0);
            Expect.That(MathF.Abs(pebble.transform.position.Y - 3.25f) < 0.02f, "a ball dropped on it rests on it: " + pebble.transform.position.Y);
            deckMesh.vertices = [new(-2, 1, -2), new(-2, 1, 2), new(2, 1, 2), new(2, 1, -2)];
            mc.sharedMesh = deckMesh;
            a.Runtime.Tick(0);
            Expect.That(Phys.Raycast(new Vector3(-1.5f, 10, 13.5f), -Vector3.UnitY, out hit, 100) && MathF.Abs(hit.point.Y - 4) < 1e-3f, $"setting the changed mesh again moves the surface ({hit.point.Y})");
            // a convex hull from a file, as the converter writes Unity's
            string folder = Paths.Scratch("physics-meshes");
            Directory.CreateDirectory(Path.Combine(folder, "collision"));
            File.WriteAllBytes(Path.Combine(folder, "collision", "tent.kcol"), CollisionMesh.Write(new CollisionMesh
            {
                Positions = [new(-1, 0, -1), new(-1, 0, 1), new(1, 0, 1), new(1, 0, -1), new(0, 2, 0)],
                Indices = [0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 4, 0, 3, 2, 0, 2, 1],
            }));
            a.Physics.ContentRoot = folder;
            var tent = a.Scene.Spawn("Tent");
            tent.transform.position = new Vector3(-15, 0, 15);
            var tc = tent.AddComponent<MeshCollider>();
            tc.convex = true;
            tc.mesh = "collision/tent.kcol";
            tc.Rebuild();
            a.Runtime.Tick(0);
            Expect.That(Phys.Raycast(new Vector3(-15, 10, 15), -Vector3.UnitY, out hit, 100) && hit.collider == tc && MathF.Abs(hit.point.Y - 2) < 0.05f,
                $"a convex mesh from a file: its peak at 2 ({hit.point.Y})");
            Expect.That(Phys.Raycast(new Vector3(-15, 1, 10), Vector3.UnitZ, out hit, 10) && hit.collider == tc, "…and solid from the side");
            a.Scene.Destroy(deck); a.Scene.Destroy(pebble); a.Scene.Destroy(tent);
            a.Runtime.Tick(0);

            // steady stepping allocates nothing
            Expect.That(rb.IsSleeping(), "a ball at rest goes to sleep");
            for (int i = 0; i < 20; i++) { a.Runtime.Tick(0); rb.AddForce(new Vector3(1, 0, 0)); Phys.Raycast(Vector3.UnitY * 5, -Vector3.UnitY, out _); }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++) { a.Runtime.Tick(0); rb.AddForce(new Vector3(1, 0, 0)); Phys.Raycast(Vector3.UnitY * 5, -Vector3.UnitY, out _); }
            Expect.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "200 frames of stepping, forces and rays allocate nothing");

            // restarting the scene rebuilds its bodies
            int bodies = a.Physics.Bodies;
            var s2 = a.Runtime.Restart(a.Scene, SceneFormat.Read(RampScene, "ramp"));
            for (int i = 0; i < 2; i++) a.Runtime.Tick(0);
            Expect.Equal(4, a.Physics.Bodies, "a restarted scene has its four bodies again (had " + bodies + ")");
            Note.Add($"ball rolled to ({p.X:F2}, {p.Y:F3}, {p.Z:F2}), spin up to {a.MaxSpin:F1} rad/s; same twice; rays, sweeps, overlaps; triggers, closest points, frozen axes, detectCollisions, typed and mesh colliders; 0 bytes a frame");
        }
        finally { a.Physics.Dispose(); }
    }
}
