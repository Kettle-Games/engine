using System.Diagnostics;
using System.Numerics;
using System.Text;
using Kettle.Animation;
using Kettle.Audio;
using Kettle.Capture;
using Kettle.GameUI;
using Kettle.InputSystem;
using Kettle.Net;
using Kettle.Physics;
using Kettle.Render;
using Kettle.Terrain;
using Phys = Kettle.Physics.Physics;

namespace Kettle.Checks;

/// <summary>What the modules (physics, sound, input, animation, terrain, capture, game UI, networking) do with bad
/// input: one broken object, file, packet or script callback may lose itself, never the process nor the module for
/// everything else. What could take the process down runs in a child process. The stress checks run a short fixed seed;
/// KETTLE_STRESS_SEED (first seed), KETTLE_STRESS_SEEDS (how many) and KETTLE_STRESS_FRAMES make a longer run.</summary>
static class ReliabilityModuleChecks
{
    // ---- a child process, for what could kill this one ----

    /// <summary>Runs <paramref name="body"/> in a child process: this runner again, with only the check
    /// <paramref name="check"/>. A child that dies or fails its check fails this one, with the last it said.</summary>
    internal static void InChild(string check, Action body, bool patches = false)
    {
        const string Variable = "KETTLE_RELIABILITY_CHILD";
        if (Environment.GetEnvironmentVariable(Variable) == check) { body(); return; }
        string exe = Environment.ProcessPath!;
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(exe) == "dotnet") psi.ArgumentList.Add(typeof(ReliabilityModuleChecks).Assembly.Location);
        psi.ArgumentList.Add(check);
        psi.Environment[Variable] = check;
        if (patches) psi.Environment["DOTNET_MODIFIABLE_ASSEMBLIES"] = "debug";
        string temp = Paths.Scratch("child-" + check);   // its scratch folders are its own
        psi.Environment["TMP"] = psi.Environment["TEMP"] = psi.Environment["TMPDIR"] = temp;
        using var p = Process.Start(psi)!;
        var said = new List<string>();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (said) said.Add(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (said) said.Add(e.Data); };
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        if (!p.WaitForExit(180_000)) { p.Kill(true); p.WaitForExit(); throw new CheckFailed("the child process hung; it last said: " + Last(said)); }
        p.WaitForExit();
        if (p.ExitCode != 0) throw new CheckFailed($"the child process ended with 0x{p.ExitCode:x8}; it last said: {Last(said)}");

        static string Last(List<string> said) { lock (said) return string.Join("\n      ", said.TakeLast(12)); }
    }

    static int Env(string name, int otherwise) => int.TryParse(Environment.GetEnvironmentVariable(name), out int v) ? v : otherwise;

    // ---- physics ----

    /// <summary>A floor, and a ball a metre above it well away from the origin.</summary>
    static (Runtime r, PhysicsSystem p, LiveScene s, Entity ball) World()
    {
        var r = new Runtime { Deterministic = true };
        var p = PhysicsModule.Register(r);
        var (s, ball) = FloorAndBall(r);
        return (r, p, s, ball);
    }

    static (LiveScene s, Entity ball) FloorAndBall(Runtime r)
    {
        var s = r.Load(new SceneData { Name = "bad" }, "bad");
        var floor = s.Spawn("Floor");
        floor.transform.position = new Vector3(100, -0.5f, 0);
        floor.AddComponent<BoxCollider>().size = new Vector3(20, 1, 20);
        return (s, Ball(s, new Vector3(100, 1.5f, 0)));
    }

    static Entity Ball(LiveScene s, Vector3 at)
    {
        var e = s.Spawn("Ball");
        e.transform.position = at;
        e.AddComponent<SphereCollider>();
        e.AddComponent<Rigidbody>();
        return e;
    }

    static void Rest(Entity ball)
    {
        ball.GetComponent<Rigidbody>().position = new Vector3(100, 1.5f, 0);
        ball.GetComponent<Rigidbody>().linearVelocity = Vector3.Zero;
    }

    static void Lands(Runtime r, Entity ball, string after)
    {
        Rest(ball);
        r.Step(60);
        var at = ball.transform.position;
        Expect.That(MathF.Abs(at.Y - 0.5f) < 0.05f && MathF.Abs(at.X - 100) < 0.1f, $"{after}: the good ball rests on the floor (it is at {at})");
        Expect.That(Phys.Raycast(new Vector3(103, 5, 3), -Vector3.UnitY, out var hit) && hit.collider.entity.name == "Floor", $"{after}: a ray still finds the floor");
    }

    [Check("reliability-physics-query-first", Order = 65)]
    static void QueryFirst() => InChild("reliability-physics-query-first", () =>
    {
        // no collider yet: Jolt isn't set up until something asks for the world
        var hits = new RaycastHit[4];
        var found = new Collider[4];
        Expect.Equal(0, Phys.OverlapSphereNonAlloc(Vector3.Zero, 1, found), "no physics at all");
        var r = new Runtime { Deterministic = true };
        using var p = PhysicsModule.Register(r);
        Expect.Equal(0, Phys.OverlapBoxNonAlloc(Vector3.Zero, Vector3.One, found), "nothing to overlap");
        Expect.Equal(0, Phys.SphereCastNonAlloc(Vector3.Zero, 1, Vector3.UnitX, hits), "nothing to sweep into");
        Expect.Equal(0, Phys.BoxCastNonAlloc(Vector3.Zero, Vector3.One, Vector3.UnitX, hits), "nor with a box");
    });

    static readonly float[] Bad = [float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0, -1, 1e30f, float.MaxValue, 1e-30f];

    [Check("reliability-physics-bad-values", Order = 65)]
    static void BadValues() => InChild("reliability-physics-bad-values", () =>
    {
        var (r, p, s, ball) = World();
        using var world = p;
        var cases = new (string name, Action<Entity, Collider, Rigidbody, float> set)[]
        {
            ("size", (e, c, b, v) => { c.size = new Vector3(v, 1, v); c.Rebuild(); }),
            ("centre", (e, c, b, v) => { c.center = new Vector3(v, 0, 0); c.Rebuild(); }),
            ("friction", (e, c, b, v) => { c.friction = v; c.bounciness = v; c.Rebuild(); }),
            ("scale", (e, c, b, v) => { e.transform.localScale = new Vector3(v, 1, 1); c.Rebuild(); }),
            ("position", (e, c, b, v) => { e.transform.position = new Vector3(0, v, 0); c.Rebuild(); }),
            ("moved to", (e, c, b, v) => { r.Step(2); e.transform.position = new Vector3(0, v, 0); }),
            ("rotation", (e, c, b, v) => { e.transform.localRotation = new Quaternion(v, 0, 0, 0); c.Rebuild(); }),
            ("turned to", (e, c, b, v) => { r.Step(2); e.transform.localRotation = new Quaternion(v, 0, 0, 0); }),
            ("mass", (e, c, b, v) => { if (b != null) b.mass = v; c.Rebuild(); }),
            ("drag", (e, c, b, v) => { if (b != null) { b.drag = v; b.angularDrag = v; } c.Rebuild(); }),
            ("velocity", (e, c, b, v) => { if (b != null) { b.linearVelocity = new Vector3(v); b.angularVelocity = new Vector3(v); } }),
            ("body position", (e, c, b, v) => { if (b != null) b.position = new Vector3(v); }),
            ("body rotation", (e, c, b, v) => { if (b != null) b.rotation = new Quaternion(v, v, v, v); }),
            ("force", (e, c, b, v) => { if (b != null) foreach (var m in Enum.GetValues<ForceMode>()) b.AddForce(new Vector3(v), m); }),
            ("torque", (e, c, b, v) => b?.AddTorque(new Vector3(v))),
        };
        foreach (var (name, set) in cases)
            foreach (float v in Bad)
                foreach (var shape in Enum.GetValues<ColliderShape>())
                    for (int kind = 0; kind < 3; kind++)
                    {
                        string what = $"{name} {v} on a {(kind == 0 ? "static" : kind == 1 ? "kinematic" : "moving")} {shape}";
                        Console.WriteLine(what);
                        var e = s.Spawn("Bad");
                        var c = e.AddComponent<Collider>();
                        c.shape = shape;
                        var b = kind == 0 ? null : e.AddComponent<Rigidbody>();
                        if (b != null) b.isKinematic = kind == 1;
                        set(e, c, b, v);
                        r.Step(3);
                        Phys.Raycast(new Vector3(0, 5, 0), -Vector3.UnitY);
                        Phys.CheckSphere(Vector3.Zero, 2);
                        s.Destroy(e);
                        r.Step(1);
                        Expect.Equal(0, r.Problems.Count, what + ": " + string.Join("; ", r.Problems));
                        var at = ball.transform.position;
                        // (a huge one does reach it, and pushes it as it should)
                        if (v >= 1e30f && float.IsFinite(v)) { Expect.That(float.IsFinite(at.LengthSquared()), $"{what}: the good ball is somewhere (it is at {at})"); Rest(ball); }
                        else Expect.That(MathF.Abs(at.X - 100) < 0.1f && at.Y > 0.4f && at.Y < 2, $"{what}: the good ball is left alone (it is at {at})");
                    }
        Lands(r, ball, "after them all");
        // bad queries find nothing, or something, and break nothing
        var found = new Collider[8];
        var hits = new RaycastHit[8];
        foreach (float v in Bad)
        {
            Console.WriteLine("queries with " + v);
            var bad = new Vector3(v, 1, 0);
            Phys.Raycast(bad, Vector3.UnitX); Phys.Raycast(Vector3.Zero, bad); Phys.Raycast(Vector3.Zero, Vector3.UnitX, out _, v);
            Phys.RaycastNonAlloc(bad, bad, hits, v);
            Phys.SphereCast(bad, 1, Vector3.UnitX, out _); Phys.SphereCast(Vector3.Zero, v, Vector3.UnitX, out _); Phys.SphereCast(Vector3.Zero, 1, bad, out _, v);
            Phys.SphereCastNonAlloc(bad, v, bad, hits, v);
            Phys.BoxCastNonAlloc(bad, bad, bad, hits, new Quaternion(v, v, v, v), v);
            Phys.CheckSphere(bad, v);
            Phys.OverlapSphereNonAlloc(bad, v, found);
            Phys.OverlapBoxNonAlloc(bad, bad, found, new Quaternion(v, 0, 0, 0));
            var c = ball.GetComponent<Collider>();
            Phys.ComputePenetration(c, bad, new Quaternion(v, 0, 0, 0), c, bad, Quaternion.Identity, out _, out _);
        }
        foreach (float v in Bad) { Console.WriteLine("gravity " + v); Phys.gravity = new Vector3(0, v, 0); r.Step(2); }
        Phys.gravity = new Vector3(0, -9.81f, 0);
        Lands(r, ball, "after bad queries and gravity");
        Expect.Equal(0, r.Problems.Count, string.Join("; ", r.Problems));
    });

    sealed class Triangles(Vector3[] points, int[] indices) : ITriangleSource
    {
        public int TriangleVersion => 1;
        public void GetTriangles(List<Vector3> p, List<int> i) { p.AddRange(points); i.AddRange(indices); }
    }

    [Check("reliability-physics-bad-meshes", Order = 65)]
    static void BadMeshes() => InChild("reliability-physics-bad-meshes", () =>
    {
        var (r, p, s, ball) = World();
        using var world = p;
        Vector3 x = Vector3.UnitX, y = Vector3.UnitY, z = Vector3.UnitZ, o = Vector3.Zero, nan = new(float.NaN);
        var meshes = new (string name, Vector3[] points, int[] indices)[]
        {
            ("empty", [], []),
            ("one point", [o, o, o], [0, 1, 2]),
            ("a line", [o, x, x * 2], [0, 1, 2]),
            ("a flat triangle", [o, x, z], [0, 1, 2]),
            ("a flat square", [o, x, x + z, z], [0, 1, 2, 0, 2, 3]),
            ("a pair of points", [o, x], [0, 1, 1]),
            ("NaN corners", [o, nan, z, y], [0, 1, 2, 0, 2, 3]),
            ("a corner at infinity", [o, new(float.PositiveInfinity, 0, 0), z, y], [0, 1, 2, 0, 2, 3]),
            ("a huge one", [o, x * 1e30f, z * 1e30f, y * 1e30f], [0, 1, 2, 0, 2, 3]),
            ("a tiny one", [o, x * 1e-20f, z * 1e-20f, y * 1e-20f], [0, 1, 2, 0, 2, 3]),
            ("indices past its corners", [o, x, z], [0, 1, 7, 0, -1, 2]),
            ("a stray index", [o, x, z, y], [0, 1, 2, 3]),
        };
        foreach (var (name, points, indices) in meshes)
            foreach (var scale in new[] { Vector3.One, Vector3.Zero, new Vector3(1, 0, 1), new Vector3(-1, 1, 1), new Vector3(float.NaN), new Vector3(1e30f) })
                for (int kind = 0; kind < 4; kind++)
                {
                    string what = $"{name} at scale {scale}{(kind switch { 0 => "", 1 => " convex", 2 => " moving", _ => " in a compound" })}";
                    Console.WriteLine(what);
                    var e = s.Spawn("Bad");
                    e.transform.localScale = scale;
                    var c = e.AddComponent<MeshCollider>();
                    c.convex = kind == 1;
                    c.sharedMesh = new Triangles(points, indices);
                    if (kind == 2) e.AddComponent<Rigidbody>();
                    if (kind == 3) e.AddComponent<BoxCollider>();
                    r.Step(3);
                    Phys.Raycast(new Vector3(0.2f, 5, 0.2f), -Vector3.UnitY);
                    Phys.CheckSphere(Vector3.Zero, 2);
                    Phys.ComputePenetration(c, Vector3.Zero, Quaternion.Identity, ball.GetComponent<Collider>(), Vector3.Zero, Quaternion.Identity, out _, out _);
                    s.Destroy(e);
                    r.Step(1);
                    Expect.Equal(0, r.Problems.Count, what + ": " + string.Join("; ", r.Problems));
                }
        Lands(r, ball, "after them all");
    });

    sealed class Throws : ICollisionShape { public JoltPhysicsSharp.Shape MakeShape(Vector3 scale) => throw new InvalidDataException("no heights"); }
    sealed class Heights : ICollisionShape { public JoltPhysicsSharp.Shape MakeShape(Vector3 scale) => Shapes.HeightField(new float[16], 4, Vector3.Zero, Vector3.One); }

    [Check("reliability-physics-one-bad-object", Order = 65, Errors = ["no heights", "no room for more than"])]
    static void OneBadObject() => InChild("reliability-physics-one-bad-object", () =>
    {
        var (r, p, s, ball) = World();
        // a shape that throws while it's made: that object has none, and everything else goes on
        var bad = s.Spawn("Bad");
        bad.AddComponent<Collider>().custom = new Throws();
        r.Step(1);
        Lands(r, ball, "with a shape that throws");
        for (int i = 0; i < 20; i++) s.Spawn("Bad " + i).AddComponent<Collider>().custom = new Throws();   // many at once: made on workers
        r.Step(1);
        Lands(r, ball, "with twenty of them");
        // a hollow shape can't be a dynamic body
        var land = s.Spawn("Land");
        land.AddComponent<Collider>().custom = new Heights();
        land.AddComponent<Rigidbody>();
        r.Step(5);
        Expect.Equal(Vector3.Zero, land.transform.position, "a moving heightfield stays put");
        Lands(r, ball, "with a moving heightfield");
        // more bodies than the world holds
        for (int i = 0; i < 16400; i++)
        {
            var e = s.Spawn("Many");
            e.transform.position = new Vector3(0, -100, i * 2);
            e.AddComponent<SphereCollider>();
        }
        r.Step(1);
        Lands(r, ball, "with a full world");
        // a rigidbody asked for its speed after its physics went away
        var body = ball.GetComponent<Rigidbody>();
        p.Dispose();
        Expect.Equal(Vector3.Zero, body.linearVelocity, "no body, no speed");
        body.linearVelocity = Vector3.One;
        body.AddForce(Vector3.One);
        Expect.That(!p.HasWorld, "and no new world is made for it");
        p.Dispose();
    });

    // ---- stress ----

    /// <summary>Each seed of a stress check, with how many frames to run it.</summary>
    [Check("reliability-physics-body-given-later", Order = 66)]
    static void BodyGivenLater()
    {
        // a child given a rigidbody of its own while playing leaves the body above it (it collided twice)
        var (r, p, s, _) = World();
        using var world = p;
        var car = s.Spawn("Car");
        car.AddComponent<BoxCollider>();
        car.AddComponent<Rigidbody>().isKinematic = true;
        var door = s.Spawn("Door", car);
        door.transform.localPosition = new Vector3(3, 5, 0);
        door.AddComponent<BoxCollider>();
        p.Sync();
        door.AddComponent<Rigidbody>().isKinematic = true;
        p.Sync();
        var at = door.transform.position;
        door.transform.position = at + new Vector3(0, 0, 50);
        r.Step(3); p.Sync();
        Expect.Equal(0, Phys.OverlapSphereNonAlloc(at, 0.2f, new Collider[4]), "nothing is left where the door was");
    }

    [Check("reliability-physics-reparent", Order = 66)]
    static void Reparent()
    {
        // a crate a script puts on a cart and takes off again: its collider goes with it, and leaves nothing behind
        var (r, p, s, _) = World();
        using var world = p;
        Entity Cart(string name, float x)
        {
            var c = s.Spawn(name);
            c.transform.position = new Vector3(x, 20, 0);
            c.AddComponent<BoxCollider>();
            c.AddComponent<Rigidbody>().isKinematic = true;
            return c;
        }
        Entity one = Cart("One", 0), two = Cart("Two", 40), crate = s.Spawn("Crate");
        var box = crate.AddComponent<BoxCollider>();
        var hits = new Collider[4];
        void On(Entity cart, Vector3 at, string what)
        {
            crate.transform.position = at;
            crate.transform.SetParent(cart?.transform);
            r.Step(2); p.Sync();
            var body = cart ?? crate;
            Expect.That(p.PartOf(box) is { } part && part.Entity == body, what + ": in the right body");
        }
        On(null, new Vector3(0, 25, 0), "on its own");
        On(one, new Vector3(3, 20, 0), "on the first cart");
        On(two, new Vector3(43, 20, 0), "on the second");
        Expect.Equal(0, Phys.OverlapSphereNonAlloc(new Vector3(3, 20, 0), 0.2f, hits), "nothing left on the first");
        On(null, new Vector3(43, 20, 0), "off again");
        two.transform.position = new Vector3(80, 20, 0);
        r.Step(2); p.Sync();
        Expect.Equal(0, Phys.OverlapSphereNonAlloc(new Vector3(83, 20, 0), 0.2f, hits), "the cart leaves without it");
        Expect.Equal(1, Phys.OverlapSphereNonAlloc(new Vector3(43, 20, 0), 0.2f, hits), "it stays where it was put");
    }

    static IEnumerable<(int seed, int frames)> Seeds(int frames)
    {
        int first = Env("KETTLE_STRESS_SEED", 1), n = Env("KETTLE_STRESS_SEEDS", 1);
        for (int i = 0; i < n; i++) { Console.WriteLine($"seed {first + i}"); yield return (first + i, Env("KETTLE_STRESS_FRAMES", frames)); }
    }

    static float Odd(Random d) => d.Next(12) switch { 0 => float.NaN, 1 => float.PositiveInfinity, 2 => 0, 3 => -1, 4 => 1e30f, _ => (float)d.NextDouble() * 2 };
    static Vector3 Spot(Random d) => new((float)d.NextDouble() * 20 - 10, (float)d.NextDouble() * 8, (float)d.NextDouble() * 20 - 10);

    [Check("reliability-physics-stress", Order = 66)]
    static void PhysicsStress() => InChild("reliability-physics-stress", () =>
    {
        foreach (var (seed, frames) in Seeds(400))
        {
            var d = new Random(seed);
            var (r, p, s, ball) = World();
            using var world = p;
            var other = r.Load(new SceneData { Name = "other" }, "other");
            var all = new List<Entity>();
            var found = new Collider[16];
            var hits = new RaycastHit[16];
            Vector3[] points = [Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY];
            Entity Any() => all.Count == 0 ? ball : all[d.Next(all.Count)];
            for (int f = 0; f < frames; f++)
            {
                for (int k = d.Next(6); k > 0; k--)
                {
                    all.RemoveAll(e => e.destroyed);
                    int act = d.Next(17);
                    var e = Any();
                    if (e == ball && act is not (0 or 1 or 12 or 13 or 15)) continue;
                    if (Env("KETTLE_STRESS_SAY", int.MaxValue) <= f) Console.WriteLine($"{f}: {act} {e.id} {Path(e)}");
                    switch (act)
                    {
                        case 0 or 1:
                            if (all.Count > 60) break;
                            e = (d.Next(4) == 0 ? other : s).Spawn("E");
                            e.transform.position = Spot(d);
                            all.Add(e);
                            break;
                        case 2 or 3:
                            Collider c = d.Next(5) switch { 0 => e.AddComponent<BoxCollider>(), 1 => e.AddComponent<SphereCollider>(), 2 => e.AddComponent<CapsuleCollider>(), 3 => e.AddComponent<Collider>(), _ => e.AddComponent<MeshCollider>() };
                            if (c is MeshCollider m) { m.convex = d.Next(2) == 0; m.sharedMesh = new Triangles(points, [0, 1, 2, 0, 2, 3, 0, 3, 1, 1, 2, 3]); }
                            if (d.Next(5) == 0) c.isTrigger = true;
                            break;
                        case 4: if (e.GetComponent<Rigidbody>() == null) e.AddComponent<Rigidbody>().isKinematic = d.Next(3) == 0; break;
                        case 5: s.Destroy(e); break;
                        case 6: e.SetActive(!e.activeSelf); break;
                        case 7: { var to = Any(); if (to != ball && to != e && to.scene == e.scene && !Under(to, e)) e.transform.SetParent(d.Next(3) == 0 ? null : to.transform); break; }
                        case 8: e.transform.localScale = new Vector3(Odd(d), Odd(d), Odd(d)); break;
                        case 9: e.transform.position = d.Next(4) == 0 ? new Vector3(Odd(d), 1, 1) : Spot(d); break;
                        case 10: if (e.GetComponent<Collider>() is { } cc) { cc.enabled = !cc.enabled; cc.size = new Vector3(Odd(d), 1, Odd(d)); cc.Rebuild(); } break;
                        case 11: if (e.GetComponent<Rigidbody>() is { } b) { b.enabled = d.Next(4) != 0; b.isKinematic = d.Next(3) == 0; b.mass = Odd(d); b.linearVelocity = new Vector3(Odd(d)); b.AddForce(new Vector3(Odd(d) * 10)); b.constraints = (RigidbodyConstraints)(d.Next(64) * 2); } break;
                        case 12: Phys.Raycast(Spot(d), Spot(d)); Phys.OverlapSphereNonAlloc(Spot(d), 3, found); Phys.SphereCastNonAlloc(Spot(d), 1, Spot(d), hits); break;
                        case 13: if (d.Next(10) == 0) { r.Unload(other); other = r.Load(new SceneData { Name = "other" }, "other"); } break;
                        case 14: if (e.GetComponent<Collider>() is { } x && Any().GetComponent<Collider>() is { } y) Phys.IgnoreCollision(x, y, d.Next(2) == 0); break;
                        case 15: if (d.Next(10) == 0) { r.Stop(); r.Play(); all.Clear(); (s, ball) = FloorAndBall(r); other = r.Load(new SceneData { Name = "other" }, "other"); } break;
                        case 16: if (e.GetComponent<Collider>() is { } gone) s.Destroy(gone); break;
                    }
                }
                r.Step(1);
                Expect.Equal(0, r.Problems.Count, $"seed {seed} frame {f}: " + string.Join("; ", r.Problems));
                // every enabled collider is in a body, and only those are
                p.Sync();   // (not every frame has a physics step)
                foreach (var e in all)
                    if (!e.destroyed)
                        foreach (var c in e.GetComponents<Collider>())
                            Expect.Equal(c.isActiveAndEnabled, p.PartOf(c) != null, $"seed {seed} frame {f}: {c.GetType().Name} on or off, and in a body or not ({Path(e)})");
            }
            Lands(r, ball, $"seed {seed}");
        }

        static string Path(Entity e) => (e.parent == null ? "" : Path(e.parent) + " / ") + (e.activeSelf ? "" : "off ") + string.Join(" ", e.GetComponents<Behaviour>().Select(b => (b.enabled ? "" : "off ") + b.GetType().Name));

        static bool Under(Entity e, Entity above) { for (; e != null; e = e.parent) if (e == above) return true; return false; }
    });

    // ---- sound ----

    [Check("reliability-audio-bad-clips", Order = 66)]
    static void BadClips()
    {
        static byte[] Wave(int rate, int extraChunk = -1, float sample = 0.5f)
        {
            var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write("RIFF"u8); w.Write(0); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16); w.Write((short)3); w.Write((short)1); w.Write(rate); w.Write(rate * 4); w.Write((short)4); w.Write((short)32);
            w.Write("data"u8); w.Write(16); for (int i = 0; i < 4; i++) w.Write(sample);
            if (extraChunk >= 0) { w.Write("junk"u8); w.Write(extraChunk); w.Write(0); }
            w.Flush();
            return ms.ToArray();
        }
        string dir = Paths.Scratch("reliability-audio");
        File.WriteAllBytes(Path.Combine(dir, "zero.wav"), Wave(0));
        File.WriteAllBytes(Path.Combine(dir, "minus.wav"), Wave(-48000));
        File.WriteAllBytes(Path.Combine(dir, "long.wav"), Wave(48000, int.MaxValue));   // its last chunk says it is 2 GB
        File.WriteAllBytes(Path.Combine(dir, "nan.wav"), Wave(48000, sample: float.NaN));
        File.WriteAllBytes(Path.Combine(dir, "empty.wav"), []);
        var r = new Runtime { Deterministic = true };
        using var audio = AudioModule.Register(r, dir, offline: true);
        Expect.That(audio.Clip("zero.wav") == null && audio.Clip("minus.wav") == null, "a clip at no rate, or a negative one, isn't played");
        Expect.That(audio.Clip("empty.wav") == null && audio.Clip("bad\0name.wav") == null, "nor an empty file, or a name no file can have");
        Expect.Equal(4, audio.Clip("long.wav")?.samples ?? 0, "a file whose last chunk is cut short keeps its sound");
        Expect.That(audio.Clip("nan.wav").data.All(float.IsFinite), "NaN samples are silence");
        Expect.Equal(0, r.Problems.Count, string.Join("; ", r.Problems));
    }

    sealed class NaNFilter : Behaviour, IAudioFilter
    {
        void IAudioFilter.Process(float[] data, int channels) => Array.Fill(data, float.NaN);
    }

    [Check("reliability-audio-bad-values", Order = 66)]
    static void BadSounds()
    {
        foreach (float v in Bad)
            foreach (string what in new[] { "volume", "pitch", "blend", "distances", "position", "scale", "listener", "master", "filter", "lowpass" })
            {
                var r = new Runtime { Deterministic = true };
                using var audio = AudioModule.Register(r, Path.GetTempPath(), offline: true);
                var s = r.Load(new SceneData { Name = "sound" }, "sound");
                AudioSource Source(string name, float hz)
                {
                    var a = s.Spawn(name).AddComponent<AudioSource>();
                    a.playOnAwake = false; a.loop = true; a.volume = 0.2f; a.clip = AudioClip.Tone(hz, 0.5f);
                    a.Play();
                    return a;
                }
                Source("Good", 440);
                var bad = Source("Bad", 300);
                r.Step(3);
                switch (what)
                {
                    case "volume": bad.volume = v; break;
                    case "pitch": bad.pitch = v; break;
                    case "blend": bad.spatialBlend = v; break;
                    case "distances": bad.spatialBlend = 1; bad.minDistance = bad.maxDistance = v; break;
                    case "position": bad.spatialBlend = 1; bad.transform.position = new Vector3(v); break;
                    case "scale": bad.PlayOneShot(AudioClip.Tone(200, 0.2f), v); break;
                    case "listener": s.Spawn("Ears").AddComponent<AudioListener>().transform.position = new Vector3(v); bad.spatialBlend = 1; break;
                    case "master": if (!float.IsFinite(v)) audio.Volume = v; break;
                    case "filter": bad.entity.AddComponent<NaNFilter>(); break;
                    case "lowpass": { var f = bad.entity.AddComponent<AudioLowPassFilter>(); f.cutoffFrequency = v; f.lowpassResonanceQ = v; break; }
                }
                r.Step(10);
                Object.Destroy(bad.entity);   // once it's gone, the good one must sound as it did
                r.Step(5);
                audio.ClearCapture();
                r.Step(10);
                float peak = 0;
                foreach (float x in audio.Captured) { if (!float.IsFinite(x)) { peak = float.NaN; break; } peak = MathF.Max(peak, MathF.Abs(x)); }
                Expect.That(peak > 0.05f && peak < 0.5f, $"after a source with {what} {v}, the good one still sounds (peak {peak})");
                Expect.Equal(0, r.Problems.Count, $"{what} {v}: " + string.Join("; ", r.Problems));
            }
    }

    // ---- input ----

    public sealed class InputThrower : Behaviour
    {
        public void Heard(InputAction.CallbackContext c) => throw new InvalidOperationException("input on purpose");
    }

    [Check("reliability-input-callbacks", Order = 66, Errors = ["on purpose"])]
    static void InputCallbacks()
    {
        var r = new Runtime { Deterministic = true };
        var s = r.Load(new SceneData { Name = "input" }, "input");
        var bad = new InputAction("bad", InputActionType.Button, "<Keyboard>/k");
        var good = new InputAction("good", InputActionType.Button, "<Keyboard>/k");
        int heard = 0, after = 0;
        var thrower = s.Spawn("Thrower").AddComponent<InputThrower>();
        bad.started += thrower.Heard;
        bad.performed += _ => throw new InvalidOperationException("a handler with no owner on purpose");
        bad.performed += _ => after++;
        good.performed += _ => heard++;
        void Any(InputEventPtr e, InputDevice d) => throw new InvalidOperationException("onEvent on purpose");
        InputSystem.InputSystem.onEvent += Any;
        try
        {
            bad.Enable(); good.Enable();
            r.Step();
            Input.SetButton("<Keyboard>/k", true);
            r.Step();   // the exceptions stay inside the frame
            Expect.That(after == 1 && heard == 1, $"the other handler and the other action hear the key ({after}, {heard})");
            Input.SetButton("<Keyboard>/k", false);
            r.Step();
        }
        finally
        {
            InputSystem.InputSystem.onEvent -= Any;
            bad.Disable(); good.Disable();
            Input.Clear();
        }
    }

    [Check("reliability-input-bad-assets", Order = 66)]
    static void InputAssets()
    {
        string dir = Paths.Scratch("reliability-input");
        void Put(string name, string json) => File.WriteAllText(Path.Combine(dir, name + ".inputactions"), json);
        Put("aCut", """{"name": "aCut", "maps": [{"name": "Player", "act""");
        Put("bList", "[1, 2]");
        Put("cWords", """{"maps": "none"}""");
        Put("dEmpty", "");
        Put("eOdd", """
            {"maps": [{"name": "Player", "actions": [{"name": "Move"}, {}],
              "bindings": [{"path": "<Keyboard>/a"}, {"action": "Move", "isComposite": "yes", "path": 3},
                {"action": "Move", "isComposite": true}, {"action": "Move", "isPartOfComposite": true}, {"action": "Move", "path": "<Keyboard>/m"}]}]}
            """);
        Put("zReliable", """{"maps": [{"name": "Player", "actions": [{"name": "Jump", "type": "Button"}], "bindings": [{"action": "Jump", "path": "<Keyboard>/j"}]}]}""");
        Expect.Equal(2, InputActionAsset.LoadAll(dir), "the assets that can be read");
        Expect.That(InputActionAsset.Loaded("zReliable")?.FindAction("Jump") != null, "the good one, after the bad ones");
        Expect.That(InputActionAsset.Loaded("eOdd").FindAction("Move").controls.Count == 1, "and what makes sense of an odd one");
    }

    // ---- animation ----

    [Check("reliability-animator", Order = 66, Errors = ["on purpose"])]
    static void AnimatorFaults() => InChild("reliability-animator", () =>
    {
        var r = new Runtime { Deterministic = true };
        AnimationModule.Register(r);
        var s = r.Load(new SceneData { Name = "rig" }, "rig");
        (Animator a, Entity bone) Rig()
        {
            var e = s.Spawn("Rig");
            var bone = s.Spawn("Bone", e);
            var a = e.AddComponent<Animator>();
            var clip = new Clip("move");
            clip.Tracks.Add(new Track(1, TrackPath.Translation, Interpolation.Linear, [0f, 1f], [0, 0, 0, 1, 0, 0]));
            clip.Events.Add(new ClipEvent(0.25f, "step"));
            a.Controller.AddFloat("speed");
            a.Controller.AddState("move", clip);
            a.Controller.AddState("none", new Clip("none"));
            return (a, bone);
        }
        static bool Fine(Entity e) => float.IsFinite(e.transform.localPosition.LengthSquared());
        // parameters and states that aren't there: a warning, and the script goes on
        var (one, bone) = Rig();
        one.SetFloat("nope", 1); one.SetBool("nope", true); one.SetTrigger("nope"); one.ResetTrigger(null); one.Play("nope"); one.CrossFade("nope", 1);
        Expect.That(one.GetFloat("nope") == 0 && !one.GetBool("nope"), "a parameter that isn't there reads as nothing");
        r.Step(5);
        // a speed that is no number, then a real one again: it plays on
        int steps = 0;
        one.Event += _ => steps++;
        foreach (float v in Bad)
        {
            Console.WriteLine("speed " + v);
            one.speed = v;
            r.Step(5);
            Expect.That(Fine(bone), $"at speed {v} the bone is somewhere");
        }
        one.speed = 1; one.Play("move", float.NaN);
        r.Step(30);
        Expect.That(bone.transform.localPosition.X > 0.3f && steps > 0, $"and then it plays on ({bone.transform.localPosition}, {steps} steps)");
        one.CrossFade("none", 0.5f); r.Step(60);
        // a listener that starts the machine again, and one that throws
        var (two, bone2) = Rig();
        two.Event += _ => two.Controller.Reset();
        r.Step(60);
        Expect.That(two.enabled && Fine(bone2) && two.CurrentState == "move", "an event that resets the machine starts it again");
        var (three, bone3) = Rig();
        three.Event += _ => throw new InvalidOperationException("event on purpose");
        r.Step(45);
        Expect.That(bone3.transform.localPosition.X > 0.5f, $"a listener that throws doesn't stop the animator ({bone3.transform.localPosition})");
    });

    // ---- terrain ----

    [Check("reliability-terrain-bad-files", Order = 66)]
    static void TerrainFiles()
    {
        string dir = Paths.Scratch("reliability-terrain");
        string[] bad =
        [
            "", "[]", "7", """{"kettle": 5}""", """{"kettle": "terrain", "size": [1]}""", """{"kettle": "terrain", "size": "big"}""",
            """{"kettle": "terrain", "resolution": 1}""", """{"kettle": "terrain", "resolution": 100000}""", """{"kettle": "terrain", "resolution": 2.5}""",
            """{"kettle": "terrain", "size": [0, 1, 5]}""", """{"kettle": "terrain", "size": [-5, 1, 5]}""", """{"kettle": "terrain", "layers": 3}""",
            """{"kettle": "terrain", "layers": [{"strokes": [{"tool": "nothing"}]}]}""", """{"kettle": "terrain", "base": {"heights": "missing.raw"}}""",
            """{"kettle": "terrain", "base": {"heights": "short.raw"}}""",
        ];
        File.WriteAllBytes(Path.Combine(dir, "short.raw"), new byte[10]);
        var r = new Runtime { Deterministic = true };
        var terrains = TerrainModule.Register(r, dir);
        for (int i = 0; i < bad.Length; i++)
        {
            File.WriteAllText(Path.Combine(dir, i + ".terrain.json"), bad[i]);
            try { Expect.That(terrains.Get(i + ".terrain.json") == null, "not a terrain: " + bad[i]); }
            catch (Exception e) when (e is not CheckFailed) { throw new CheckFailed($"{e.GetType().Name} out of {bad[i]}"); }
        }
    }

    [Check("reliability-terrain-reshaped", Order = 66)]
    static void TerrainReshaped()
    {
        // a terrain given another shape while the meshes its Awake asked for are being built beside it
        for (int i = 0; i < 12; i++)
        {
            var r = new Runtime { Deterministic = true };
            var terrains = TerrainModule.Register(r, null);
            var data = new TerrainData { Resolution = 1025 };
            data.Rebuild();
            terrains.Add("ground", data);
            var scene = new SceneData { Name = "land" };
            var o = new ObjectData { Id = ObjectId.New(), Name = "Ground" };
            o.Components.Add(new ComponentData { Type = "Transform", Id = ObjectId.New() });
            var c = new ComponentData { Type = "Terrain", Id = ObjectId.New() };
            c.Fields.Add(new("data", Value.Of("ground"))); c.Fields.Add(new("collide", Value.Of(false)));
            o.Components.Add(c);
            scene.Insert(o, -1);
            var s = r.Load(scene, "land");
            var t = s.Find("Ground").GetComponent<Kettle.Terrain.Terrain>();
            Thread.Sleep(i);
            data.Resolution = 65; data.Rebuild();
            t.terrainData = data;   // waits for the build
            Expect.That(t.ChunkCount >= 0, "its chunks can be asked for");
            r.Unload(s);
            Expect.Equal(0, r.Problems.Count, string.Join("; ", r.Problems));
        }
    }

    // ---- capture ----

    sealed class FullDisk(int room) : MemoryStream
    {
        void Take(int n) { if ((room -= n) < 0) throw new IOException("There is not enough space on the disk."); }
        public override void Write(byte[] b, int o, int n) => Take(n);
        public override void Write(ReadOnlySpan<byte> b) => Take(b.Length);
    }

    [Check("reliability-capture-full-disk", Order = 76)]
    static void CaptureFullDisk()
    {
        _ = RenderChecks.Device;   // skip without a GPU
        InChild("reliability-capture-full-disk", () =>
        {
            var r = new Runtime { Deterministic = true };
            RenderModule.Register(r.Types);
            var scene = r.Load(new SceneData { Name = "film" }, "film");
            scene.Spawn("Camera").AddComponent<Camera>();
            using var renderer = RenderChecks.NewRenderer(64, 36);
            string file = Path.Combine(Paths.Scratch("reliability-capture"), "taken");
            File.WriteAllText(file, "a file where the folder should be");
            Expect.Throws<IOException>(() => new LiveCapture(renderer, Path.Combine(file, "x.y4m")).Dispose(), "no folder to write to");   // (and nothing of the GPU's leaks)
            using var cap = new LiveCapture(renderer, Path.Combine(Path.GetDirectoryName(file)!, "full.y4m"), into: new FullDisk(64 * 36 * 5)) { Lossless = true };
            for (int i = 0; i < 40; i++) { r.Tick(0); renderer.Render(scene, cap.Readback); cap.Frame(); }
            cap.Dispose();
            Expect.Equal(3L, cap.Written, "the frames there was room for");
            Expect.That(cap.Failed != null && cap.Written + cap.Dropped == 40, $"the rest are dropped, and why is said ({cap.Failed}; {cap.Dropped} dropped)");
        });
    }

    // ---- game UI ----

    sealed class ThrowingGraphic : MaskableGraphic { protected override void OnPopulateMesh(VertexHelper vh) => throw new InvalidOperationException("mesh on purpose"); }
    sealed class StrayGraphic : MaskableGraphic
    {
        protected override void OnPopulateMesh(VertexHelper vh) { vh.Clear(); vh.AddVert(Vector3.Zero, Color.white, Vector2.Zero); vh.AddTriangle(0, 1, 2); }
    }

    static RectTransform Element(LiveScene s, string name, Entity parent, params Type[] types)
    {
        var rt = (RectTransform)s.Spawn(name, new[] { typeof(RectTransform) }.Concat(types).ToArray()).transform;
        rt.SetParent(parent.transform, false);
        return rt;
    }

    [Check("reliability-ui-one-bad-element", Order = 66, Errors = ["on purpose"])]
    static void BadElements()
    {
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var ui = GameUiModule.Register(r, GameUiChecks.Text);
        ui.Width = 640; ui.Height = 360;
        var s = r.Load(new SceneData { Name = "menu" }, "menu");
        var canvas = s.Spawn("Menu", typeof(Canvas));
        // a child whose least size is more than its group has, told to fill it
        var group = Element(s, "Group", canvas, typeof(HorizontalLayoutGroup));
        group.sizeDelta = new Vector2(50, 20);
        var wide = Element(s, "Wide", group.entity, typeof(LayoutElement));
        wide.GetComponent<LayoutElement>().minHeight = 90;
        // graphics of the game's own that throw, or name corners they don't have
        Element(s, "Throws", canvas, typeof(ThrowingGraphic));
        Element(s, "Stray", canvas, typeof(StrayGraphic));
        Canvas.WillRenderCanvases bad = () => throw new InvalidOperationException("willRender on purpose");
        int told = 0;
        Canvas.WillRenderCanvases good = () => told++;
        Canvas.willRenderCanvases += bad;
        Canvas.willRenderCanvases += good;
        // after them all, one that must still be laid out each frame
        var last = Element(s, "Last", canvas, typeof(Image));
        try
        {
            r.Step(3);
            last.sizeDelta = new Vector2(123, 45);
            r.Step(1);
            Expect.That(MathF.Abs(last.canvasRect.width - 123) < 0.01f, $"the element after the bad ones is drawn where it now is ({last.canvasRect})");
            Expect.That(told >= 4, "the other handler hears each frame");
            Expect.That(MathF.Abs(wide.rect.height - 90) < 0.01f, $"the child keeps its least size ({wide.rect})");
            foreach (var p in r.Problems) Expect.That(p.Contains("on purpose"), p);
        }
        finally { Canvas.willRenderCanvases -= bad; Canvas.willRenderCanvases -= good; }

        // toggles taken out of their group by a listener while the group turns them off
        var g = s.Spawn("Group").AddComponent<ToggleGroup>();
        var toggles = new Toggle[4];
        for (int i = 0; i < 4; i++) { toggles[i] = Element(s, "T" + i, canvas, typeof(Toggle)).GetComponent<Toggle>(); toggles[i].SetIsOnWithoutNotify(true); }
        foreach (var t in toggles) { t.group = g; t.onValueChanged.AddListener(on => { if (!on) t.group = null; }); }
        g.SetAllTogglesOff();
        Expect.That(toggles.All(t => !t.isOn), "every toggle is off");

        // a text field whose saved text was made shorter than where its caret is
        var field = Element(s, "Field", canvas, typeof(TMP_InputField)).GetComponent<TMP_InputField>();
        field.text = "hello";
        r.Step(1);
        field.ActivateInputField();
        typeof(TMP_InputField).GetField("m_Text", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(field, "");
        Expect.That(TMP_InputField.TypeInFocused("a") && field.text == "a", "typing goes on: " + field.text);
        field.onValidateInput = (_, _, _) => throw new InvalidOperationException("validate on purpose");
        TMP_InputField.TypeInFocused("b");
        Expect.Equal("a", field.text, "a validator that throws lets nothing in");
        field.DeactivateInputField();

        // a deep menu: the cost of a rectangle grows with its depth, not doubles with it
        var parent = canvas;
        for (int i = 0; i < 24; i++) { var e = Element(s, "Deep " + i, parent); e.anchorMin = Vector2.Zero; e.anchorMax = Vector2.One; parent = e.entity; }
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 3; i++) _ = ((RectTransform)parent.transform).rect;
        Expect.That(clock.Elapsed.TotalSeconds < 0.2, $"a rectangle 24 deep read three times in {clock.ElapsedMilliseconds} ms");
    }

    // ---- networking ----

    /// <summary>A transport with nobody at the other end: a check hands the session its messages.</summary>
    sealed class Wire : IPeerTransport
    {
        public readonly Queue<(int from, byte[] bytes)> Coming = new();
        public readonly List<Exception> Thrown = new();
        public readonly List<byte> Sent = new();
        public bool IsServer { get; private set; }
        public bool IsRunning => true;
        public int LocalPort => 1;
        public event Action<int> Connected;
        public event Action<int, string> Disconnected;
        public event Action<int, NetReader, NetDelivery> Received;
        public event Action<string> Failed { add { } remove { } }
        public bool StartServer(string a, int p, int m, string k) => IsServer = true;
        public bool StartClient(string a, int p, string k) => true;
        public void Greet(int id) => Connected?.Invoke(id);
        public void Drop(int id) => Disconnected?.Invoke(id, "gone");
        public void Poll()
        {
            while (Coming.TryDequeue(out var m))
                try { Received?.Invoke(m.from, new NetReader(m.bytes), NetDelivery.Reliable); }
                catch (Exception e) { Thrown.Add(e); }   // as the real transports do
        }
        public void Send(int c, byte[] data, int length, NetDelivery d) => Sent.Add(data[0]);
        public int MaxUnreliableSize(int c) => 1000;
        public double RoundTripSeconds(int c) => 0;
        public void Disconnect(int c) { }
        public void Shutdown() { }
    }

    const byte Hello = 1, Welcome = 2, Spawn = 3, Ready = 11, Synced = 12, Scene = 13, SceneDone = 14, SceneAll = 15, Peer = 10;

    static byte[] Packet(byte msg, Action<NetWriter> rest = null)
    {
        var w = new NetWriter();
        w.WriteByte(msg);
        rest?.Invoke(w);
        return w.ToArray();
    }

    static byte[] SpawnOf(ulong id) => Packet(Spawn, w => { w.WriteULong(id); w.WriteInt(0); w.WriteBool(false); w.WriteString("pawn"); w.WriteUnmanaged(Vector3.Zero); w.WriteUnmanaged(Quaternion.Identity); });

    [Check("reliability-net-messages", Order = 77, Errors = ["on purpose", "isn't here"])]
    static void NetMessages()
    {
        // addresses and ports that can't be
        var (r, net) = NetChecks.Machine();
        Expect.That(!net.Join("127.0.0.1", 70000) && net.Ended != null && !net.IsClient, "a port that can't be: " + net.Ended);
        Expect.That(!net.Host(0, "not an address") && !net.Host(70000, "127.0.0.1") && !net.IsConnected, "nor hosted on");
        Expect.That(net.Host(0, "127.0.0.1"), "and then a good one works");
        var (_, second) = NetChecks.Machine();
        Expect.That(!second.Host(net.Port, "127.0.0.1") && second.Ended != null, "a port already taken: " + second.Ended);
        net.Shutdown();

        // lengths that lie
        Expect.Throws<IndexOutOfRangeException>(() => new NetReader(new byte[8]).ReadSpan(-1), "a negative length");
        Expect.Throws<IndexOutOfRangeException>(() => { var x = new NetReader(new byte[8]); x.ReadInt(); x.Skip(int.MaxValue); }, "one past counting");

        // a player that shuts down on hearing it has joined: what came after in the same poll isn't its any more
        var wire = new Wire();
        net.Join("x", 1, wire);
        ulong before = (ulong)net.Objects.Count;
        void Leave(ulong _) => net.Shutdown();
        net.Manager.OnClientConnectedCallback += Leave;
        wire.Greet(0);
        wire.Coming.Enqueue((0, Packet(Welcome, w => { w.WriteInt(1); w.WriteString(""); })));
        wire.Coming.Enqueue((0, Packet(Synced, w => w.WriteInt(0))));
        wire.Coming.Enqueue((0, SpawnOf(900)));
        wire.Coming.Enqueue((0, Packet(Welcome, w => { w.WriteInt(1); w.WriteString(""); })));
        r.Step(2);
        net.Manager.OnClientConnectedCallback -= Leave;
        Expect.That(!net.IsConnected && (ulong)net.Objects.Count == before, $"shut down stays shut down ({net.Objects.Count} objects)");

        // a scene this machine doesn't have: it says so and goes on, rather than hold every message for ever
        r.FindScene = _ => null;
        wire = new Wire();
        net.Join("x", 1, wire);
        wire.Coming.Enqueue((0, Packet(Welcome, w => { w.WriteInt(1); w.WriteString(""); })));
        wire.Coming.Enqueue((0, Packet(Synced, w => w.WriteInt(0))));
        wire.Coming.Enqueue((0, Packet(Scene, w => { w.WriteString("Nowhere"); w.WriteByte(0); })));
        wire.Coming.Enqueue((0, Packet(SceneAll, w => { w.WriteString("Nowhere"); w.WriteByte(0); w.WriteInt(int.MaxValue); })));
        wire.Coming.Enqueue((0, SpawnOf(901)));
        r.Step(2);
        Expect.That(net.Objects.ContainsKey(901), "messages after it are still heard");
        Expect.That(wire.Sent.Contains(SceneDone), "and the host isn't kept waiting");
        Expect.That(wire.Thrown.Count == 1 && wire.Thrown[0] is FormatException, "a list longer than its message is refused: " + string.Join("; ", wire.Thrown.Select(e => e.Message)));
        net.Shutdown();

        // a host's handler that throws as a player leaves doesn't keep the others from hearing
        wire = new Wire();
        net.Host(0, via: wire);
        int left = 0;
        net.PlayerLeft += _ => throw new InvalidOperationException("PlayerLeft on purpose");
        net.PlayerLeft += _ => left++;
        wire.Coming.Enqueue((5, Packet(Hello))); wire.Coming.Enqueue((5, Packet(Ready)));
        r.Step(1);
        wire.Drop(5);
        Expect.Equal(1, left, "the second handler hears the player leave");
        net.Shutdown();
    }

    [Check("reliability-net-garbage", Order = 77, Errors = ["has no RPC", "which isn't here", "no such prefab"])]
    static void NetGarbage()
    {
        foreach (var (seed, frames) in Seeds(1500))
            foreach (bool host in new[] { true, false })
            {
                var d = new Random(seed);
                var (r, net) = NetChecks.Machine();
                var wire = new Wire();
                if (host) { net.Host(0, via: wire); for (int i = 1; i <= 3; i++) { wire.Coming.Enqueue((i, Packet(Hello))); wire.Coming.Enqueue((i, Packet(Ready))); } }
                else
                {
                    net.Join("x", 1, wire);
                    wire.Coming.Enqueue((0, Packet(Welcome, w => { w.WriteInt(1); w.WriteString(""); })));
                    wire.Coming.Enqueue((0, Packet(Synced, w => w.WriteInt(0))));
                }
                r.Step(2);
                for (int f = 0; f < frames; f++)
                {
                    for (int k = d.Next(5); k > 0; k--)
                    {
                        // a message's kind, then an object that is there (else the rest is never looked at), then anything
                        var bytes = new byte[d.Next(80)];
                        d.NextBytes(bytes);
                        if (bytes.Length > 0) bytes[0] = (byte)(d.Next(19) is var kind && !host && kind == Welcome ? 0 : kind);
                        if (bytes.Length > 12 && d.Next(4) != 0 && net.Objects.Count > 0)
                        {
                            BitConverter.TryWriteBytes(bytes.AsSpan(1), net.Objects.Keys.ElementAt(d.Next(net.Objects.Count)));
                            bytes[9] = (byte)d.Next(3);
                        }
                        wire.Coming.Enqueue((host ? 1 + d.Next(3) : 0, bytes));
                    }
                    r.Step(1);
                    foreach (var e in wire.Thrown)
                        Expect.That(e is IndexOutOfRangeException or FormatException or InvalidDataException, $"seed {seed} frame {f} {(host ? "host" : "player")}: only a malformed message is refused, not {e}");
                    wire.Thrown.Clear();
                    foreach (var p in r.Problems) throw new CheckFailed($"seed {seed} frame {f} {(host ? "host" : "player")}: {p}");
                }
                Expect.That(net.IsConnected, "still in the room");
                net.Shutdown();
            }
    }

    // ---- everything together ----

    [Check("reliability-modules-stress", Order = 77)]
    static void ModulesStress()
    {
        foreach (var (seed, frames) in Seeds(400))
        {
            var d = new Random(seed);
            var r = new Runtime { Deterministic = true };
            RenderModule.Register(r.Types);
            using var physics = PhysicsModule.Register(r);
            using var audio = AudioModule.Register(r, Path.GetTempPath(), offline: true);
            audio.Capture = false;
            AnimationModule.Register(r);
            var terrains = TerrainModule.Register(r, null);
            var ui = GameUiModule.Register(r, GameUiChecks.Text);
            ui.Width = 640; ui.Height = 360;
            var tone = AudioClip.Tone(300, 0.1f);
            var clip = new Clip("move");
            clip.Tracks.Add(new Track(1, TrackPath.Translation, Interpolation.Linear, [0f, 1f], [0, 0, 0, 1, 0, 0]));
            clip.Events.Add(new ClipEvent(0.1f, "e"));
            Type[] ui1 = [typeof(Image), typeof(Button), typeof(TextMeshProUGUI), typeof(HorizontalLayoutGroup), typeof(VerticalLayoutGroup), typeof(GridLayoutGroup), typeof(LayoutElement),
                typeof(ContentSizeFitter), typeof(CanvasGroup), typeof(Mask), typeof(RectMask2D), typeof(Slider), typeof(Toggle), typeof(ScrollRect), typeof(TMP_InputField), typeof(CanvasScaler)];
            LiveScene s = null;
            Entity canvas = null;
            var all = new List<Entity>();
            void Fresh()
            {
                r.Stop(); r.Play();
                all.Clear();
                s = r.Load(new SceneData { Name = "all" }, "all");
                canvas = s.Spawn("Canvas", typeof(Canvas));
                s.Spawn("Events", typeof(EventSystem));
                s.Spawn("Ears", typeof(AudioListener));
            }
            Fresh();
            for (int f = 0; f < frames; f++)
            {
                for (int k = d.Next(6); k > 0; k--)
                {
                    all.RemoveAll(e => e.destroyed);
                    var e = all.Count > 0 ? all[d.Next(all.Count)] : canvas;
                    int act = d.Next(13);
                    if (Env("KETTLE_STRESS_SAY", int.MaxValue) <= f) Console.WriteLine($"{f}: {act} {e.name}");
                    switch (act)
                    {
                        case 0 or 1 when all.Count < 60:
                        {
                            var parent = e == canvas || e.transform is RectTransform ? e : canvas;
                            all.Add(Element(s, "UI", parent, ui1[d.Next(ui1.Length)]).entity);
                            break;
                        }
                        case 2 when e.transform is RectTransform && e != canvas: { var t = ui1[d.Next(ui1.Length)]; if (!e.components.Any(c => t.IsInstanceOfType(c))) e.AddComponent(t); break; }
                        case 3 when e.transform is RectTransform rt && e != canvas: rt.sizeDelta = new Vector2(Odd(d) * 100, Odd(d) * 100); rt.anchorMax = new Vector2(Odd(d), 1); rt.localScale = new Vector3(Odd(d), Odd(d), 1); break;
                        case 4 when e.GetComponent<LayoutElement>() is { } le: le.minWidth = Odd(d) * 200; le.preferredHeight = Odd(d) * 200; le.flexibleWidth = Odd(d); break;
                        case 5 when e != canvas: Object.Destroy(e); break;
                        case 6 when e != canvas: e.SetActive(!e.activeSelf); break;
                        case 7:
                        {
                            var a = s.Spawn("Sound").AddComponent<AudioSource>();
                            all.Add(a.entity);
                            a.clip = tone; a.loop = d.Next(2) == 0; a.volume = Odd(d); a.pitch = Odd(d); a.spatialBlend = Odd(d); a.transform.position = new Vector3(Odd(d));
                            a.Play(); a.PlayOneShot(tone, Odd(d));
                            break;
                        }
                        case 8:
                        {
                            var rig = s.Spawn("Rig"); s.Spawn("Bone", rig);
                            all.Add(rig);
                            var an = rig.AddComponent<Animator>();
                            an.Controller.AddState("move", clip); an.Controller.AddState("rest", new Clip("rest"));
                            an.speed = Odd(d); an.applyRootMotion = d.Next(2) == 0;
                            int which = d.Next(4);
                            an.Event += _ => { if (which == 0) an.Controller.Reset(); else if (which == 1) Object.Destroy(rig); else if (which == 2) rig.SetActive(false); };
                            break;
                        }
                        case 9 when e.GetComponent<Animator>() is { } an: if (d.Next(2) == 0) an.CrossFade("rest", Odd(d)); else an.Play("move", Odd(d)); an.SetFloat("none", 1); break;
                        case 10 when d.Next(6) == 0:
                        {
                            var data = new TerrainData { Resolution = d.Next(2, 40) };
                            data.Rebuild();
                            var t = s.Spawn("Ground").AddComponent<Kettle.Terrain.Terrain>();
                            t.terrainData = data;
                            all.Add(t.entity);
                            if (d.Next(2) == 0) { data.Resolution = d.Next(2, 40); if (d.Next(2) == 0) data.Rebuild(); }
                            break;
                        }
                        case 11: ui.Input.ClearPointers(); ui.Input.AddPointer(0, d.Next(640), d.Next(360), d.Next(2) == 0); break;
                        case 12 when d.Next(20) == 0: Fresh(); break;
                    }
                }
                r.Step(1);
                Expect.Equal(0, r.Problems.Count, $"seed {seed} frame {f}: " + string.Join("; ", r.Problems));
            }
            r.Stop();
            Expect.That(audio.VoicesInUse == 0 && physics.Bodies == 0, $"seed {seed}: nothing left after Stop ({audio.VoicesInUse} voices, {physics.Bodies} bodies)");
        }
    }
}
