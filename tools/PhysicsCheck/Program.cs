using System;
using System.Collections.Generic;
using System.Diagnostics;
using Kettle.Compat;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

// Builds small scenes with the compat object model and checks the physics against Unity/PhysX behaviour.
// Usage: dotnet run --project tools/PhysicsCheck [-- C:\Projects\bards]
static class P
{
    static int fails, checks;
    static void Ok(bool c, string what)
    {
        checks++;
        if (!c) { fails++; Console.WriteLine("FAIL: " + what); }
    }
    static bool Near(float a, float b, float e = 1e-3f) => MathF.Abs(a - b) <= e;
    static bool Near(Vector3 a, Vector3 b, float e = 1e-3f) => Near(a.x, b.x, e) && Near(a.y, b.y, e) && Near(a.z, b.z, e);
    static string S(Vector3 v) => v.ToString("F3");

    static readonly Dictionary<Mesh, (Vector3[], int[], int)> meshes = new Dictionary<Mesh, (Vector3[], int[], int)>();
    static readonly Dictionary<TerrainData, (int, Vector3, float[,], int, RectInt)> terrains = new Dictionary<TerrainData, (int, Vector3, float[,], int, RectInt)>();

    static void Run(int frames, float dt = 1f / 60f) { for (int i = 0; i < frames; i++) PlayerLoop.Frame(dt); }

    static GameObject Box(string name, Vector3 pos, Vector3 size, int layer = 0)
    {
        var go = new GameObject(name);
        go.layer = layer;
        go.transform.position = pos;
        go.AddComponent<BoxCollider>().size = size;
        return go;
    }

    static int Main(string[] args)
    {
        string bards = args.Length > 0 ? args[0] : @"C:\Projects\bards";
        Engine.ProjectRoot = bards;
        PhysicsSystems.Init();
        PhysicsMeshSource.Get = m => meshes[m];
        PhysicsTerrainSource.Get = d => terrains[d];
        Time.fixedDeltaTime = 1f / 60f;

        Console.WriteLine($"gravity {S(Physics.gravity)}, queriesHitTriggers {Physics.queriesHitTriggers}, layer 2 '{LayerMask.LayerToName(2)}', layer 8 '{LayerMask.LayerToName(8)}'");
        Ok(Near(Physics.gravity, new Vector3(0, -9.81f, 0)), "gravity from DynamicsManager");
        Ok(LayerMask.NameToLayer("Water") == 4 && LayerMask.LayerToName(8) == "Instrument UI", "layer names from TagManager");

        // ---- ground and a falling ball ----
        var ground = Box("Ground", new Vector3(0, 0, 0), new Vector3(40, 1, 40));
        var ball = new GameObject("Ball");
        ball.transform.position = new Vector3(0, 5, 0);
        ball.AddComponent<SphereCollider>().radius = 0.5f;
        var ballRb = ball.AddComponent<Rigidbody>();
        Ok(ballRb.attachedRigidbodyCheck(), "collider.attachedRigidbody is the ball's");
        Run(150);
        Console.WriteLine($"ball after 2.5 s: {S(ball.transform.position)} v {S(ballRb.linearVelocity)}");
        Ok(Near(ball.transform.position.y, 1.0f, 0.02f), "ball rests on the box (y≈1)");
        Ok(ballRb.linearVelocity.magnitude < 0.05f, "ball at rest");
        Ok(Near(ballRb.position, ball.transform.position, 1e-4f), "rb.position matches transform after a step");

        // ---- raycasts ----
        var col = ground.GetComponent<BoxCollider>();
        Ok(Physics.Raycast(new Vector3(3, 10, 0), Vector3.down, out var hit, 100f), "raycast down hits ground");
        Ok((object)hit.collider == col, "raycast hit collider is the ground");
        Ok(Near(hit.distance, 9.5f) && Near(hit.point, new Vector3(3, 0.5f, 0)) && Near(hit.normal, Vector3.up), $"raycast distance/point/normal ({hit.distance}, {S(hit.point)}, {S(hit.normal)})");
        Ok(hit.transform == ground.transform && hit.rigidbody == null, "hit.transform / hit.rigidbody");
        Ok(Physics.Raycast(new Vector3(0, 10, 0), Vector3.down, out hit, 100f) && (object)hit.collider == ball.GetComponent<SphereCollider>() && Near(hit.distance, 8.5f, 0.03f), $"raycast hits the ball first ({hit.distance})");
        Ok(hit.rigidbody == ballRb && hit.transform == ball.transform, "hit.rigidbody for the ball");
        Ok(!Physics.Raycast(new Vector3(3, 0, 0), Vector3.down, 100f), "ray starting inside a box doesn't hit it");
        Ok(!Physics.Raycast(new Vector3(3, 10, 0), Vector3.down, 5f), "ray too short");
        Ok(!Physics.Raycast(new Vector3(3, 10, 0), Vector3.up, 100f), "ray pointing away");
        var rh = new RaycastHit[8];
        int n = Physics.RaycastNonAlloc(new Vector3(0, 10, 0), Vector3.down, rh, 100f);
        Ok(n == 2, $"RaycastNonAlloc hits ball and ground ({n})");
        Ok(Physics.Linecast(new Vector3(3, 2, 0), new Vector3(3, -2, 0)), "linecast");

        // ---- sweeps ----
        n = Physics.SphereCastNonAlloc(new Vector3(3, 5, 0), 0.25f, Vector3.down, rh, 10f);
        Ok(n == 1 && Near(rh[0].distance, 4.25f) && Near(rh[0].normal, Vector3.up) && Near(rh[0].point, new Vector3(3, 0.5f, 0), 0.01f),
            $"SphereCastNonAlloc onto ground (n {n}, d {rh[0].distance}, n {S(rh[0].normal)}, p {S(rh[0].point)})");
        n = Physics.SphereCastNonAlloc(new Vector3(3, 0.4f, 0), 0.25f, Vector3.down, rh, 10f);
        Ok(n == 1 && rh[0].distance == 0f && rh[0].point == Vector3.zero && Near(rh[0].normal, Vector3.up), "sweep starting inside: distance 0, point zero, normal -direction");
        Ok(!Physics.SphereCast(new Vector3(3, 0.4f, 0), 0.25f, Vector3.down, out _, 10f), "single SphereCast skips initial overlaps");
        Ok(Physics.SphereCast(new Vector3(3, 5, 0), 0.25f, Vector3.down, out hit, 10f) && Near(hit.distance, 4.25f), "SphereCast");
        n = Physics.BoxCastNonAlloc(new Vector3(-3, 5, 0), new Vector3(0.5f, 0.5f, 0.5f), Vector3.down, rh, Quaternion.identity, 10f);
        Ok(n == 1 && Near(rh[0].distance, 4.0f) && Near(rh[0].normal, Vector3.up), $"BoxCastNonAlloc (d {rh[0].distance})");
        n = Physics.BoxCastNonAlloc(new Vector3(-3, 5, 0), new Vector3(0.5f, 0.5f, 0.5f), Vector3.down, rh, Quaternion.Euler(0, 45, 0), 10f);
        Ok(n == 1 && Near(rh[0].distance, 4.0f), "BoxCastNonAlloc rotated");
        Ok(Physics.CapsuleCast(new Vector3(-6, 5, 0), new Vector3(-6, 6, 0), 0.5f, Vector3.down, out hit, 10f) && Near(hit.distance, 4.0f), $"CapsuleCast (d {hit.distance})");
        // sideways into a wall
        var wall = Box("Wall", new Vector3(10, 3, 0), new Vector3(1, 4, 4));
        Ok(Physics.SphereCast(new Vector3(5, 3, 0), 0.5f, Vector3.right, out hit, 10f) && Near(hit.distance, 4.0f) && Near(hit.normal, Vector3.left), $"sphere cast into a wall (d {hit.distance} n {S(hit.normal)})");

        // ---- overlaps, layers, triggers ----
        var cols = new Collider[16];
        n = Physics.OverlapSphereNonAlloc(new Vector3(3, 0.6f, 0), 0.2f, cols);
        Ok(n == 1 && (object)cols[0] == col, "OverlapSphereNonAlloc finds the ground");
        var layered = Box("Layer8", new Vector3(6, 2, 6), Vector3.one, layer: 8);
        Ok(Physics.OverlapSphereNonAlloc(new Vector3(6, 2, 6), 0.3f, cols, ~(1 << 8)) == 0, "layer mask excludes layer 8");
        Ok(Physics.OverlapSphereNonAlloc(new Vector3(6, 2, 6), 0.3f, cols, 1 << 8) == 1, "layer mask includes layer 8");
        Ok(!Physics.Raycast(new Vector3(6, 10, 6), Vector3.down, out hit, 100f, ~(1 << 8)) || (object)hit.collider == col, "raycast mask skips layer 8");
        Ok(Physics.Raycast(new Vector3(6, 10, 6), Vector3.down, out hit, 100f) && hit.collider.gameObject == layered, "raycast default mask hits layer 8");
        var ignoreRaycast = Box("IgnoreRaycast", new Vector3(-6, 2, 6), Vector3.one, layer: 2);
        Ok(!Physics.Raycast(new Vector3(-6, 10, 6), Vector3.down, out hit, 100f) || hit.collider.gameObject != ignoreRaycast, "DefaultRaycastLayers skips Ignore Raycast");
        var trig = new GameObject("Trigger");
        trig.transform.position = new Vector3(-6, 2, -6);
        var ts = trig.AddComponent<SphereCollider>();
        ts.isTrigger = true;
        Ok(Physics.OverlapSphereNonAlloc(new Vector3(-6, 2, -6), 0.1f, cols, ~0, QueryTriggerInteraction.Collide) == 1, "trigger found with Collide");
        Ok(Physics.OverlapSphereNonAlloc(new Vector3(-6, 2, -6), 0.1f, cols, ~0, QueryTriggerInteraction.Ignore) == 0, "trigger skipped with Ignore");
        Ok(Physics.OverlapSphereNonAlloc(new Vector3(-6, 2, -6), 0.1f, cols, ~0, QueryTriggerInteraction.UseGlobal) == (Physics.queriesHitTriggers ? 1 : 0), "trigger with UseGlobal follows queriesHitTriggers");
        Ok(!Physics.Raycast(new Vector3(-6, 10, -6), Vector3.down, out hit, 100f, ~0, QueryTriggerInteraction.Ignore) || !hit.collider.isTrigger, "raycast Ignore skips triggers");
        n = Physics.OverlapBoxNonAlloc(new Vector3(0, 1, 0), new Vector3(0.3f, 0.3f, 0.3f), cols, Quaternion.identity);
        Ok(n == 1 && cols[0].gameObject == ball, $"OverlapBoxNonAlloc finds the ball ({n})");
        Ok(Physics.CheckSphere(new Vector3(0, 1, 0), 0.1f) && !Physics.CheckSphere(new Vector3(0, 3, 0), 0.1f), "CheckSphere");

        // ---- bounds / closest point ----
        var bb = col.bounds;
        Ok(Near(bb.center, Vector3.zero) && Near(bb.size, new Vector3(40, 1, 40)), "BoxCollider.bounds");
        Ok(Near(col.ClosestPoint(new Vector3(0, 5, 0)), new Vector3(0, 0.5f, 0)), "BoxCollider.ClosestPoint");
        Ok(Near(col.ClosestPoint(new Vector3(1, 0.2f, 1)), new Vector3(1, 0.2f, 1)), "ClosestPoint inside returns the point");
        var sc = ball.GetComponent<SphereCollider>();
        Ok(Near(sc.ClosestPoint(ball.transform.position + new Vector3(3, 0, 0)), ball.transform.position + new Vector3(0.5f, 0, 0), 0.01f), "SphereCollider.ClosestPoint");
        Ok(Near(col.ClosestPointOnBounds(new Vector3(30, 0, 0)), new Vector3(20, 0, 0)), "ClosestPointOnBounds");

        // ---- ComputePenetration: a capsule sunk into the box ----
        var capGo = new GameObject("Capsule");
        capGo.transform.position = new Vector3(0, 50, 30);   // away from everything: ComputePenetration uses the given pose
        var cap = capGo.AddComponent<CapsuleCollider>();
        cap.radius = 0.5f; cap.height = 2f;
        Run(1);
        bool pen = Physics.ComputePenetration(cap, new Vector3(5, 0.8f, 5), Quaternion.identity, col, ground.transform.position, ground.transform.rotation, out var dir, out float dist);
        Ok(pen && Near(dir, Vector3.up, 0.01f) && Near(dist, 0.7f, 0.01f), $"ComputePenetration capsule out of box (dir {S(dir)} dist {dist})");
        pen = Physics.ComputePenetration(cap, new Vector3(5, 3f, 5), Quaternion.identity, col, ground.transform.position, ground.transform.rotation, out dir, out dist);
        Ok(!pen, "ComputePenetration: no overlap → false");
        pen = Physics.ComputePenetration(cap, new Vector3(9.8f, 3f, 0), Quaternion.identity, wall.GetComponent<BoxCollider>(), wall.transform.position, wall.transform.rotation, out dir, out dist);
        Ok(pen && Near(dir, Vector3.left, 0.01f) && Near(dist, 0.8f, 0.01f), $"ComputePenetration capsule out of wall sideways (dir {S(dir)} dist {dist})");
        // with B posed somewhere else than it is
        pen = Physics.ComputePenetration(cap, new Vector3(5, 100.8f, 5), Quaternion.identity, col, new Vector3(0, 100, 0), Quaternion.identity, out dir, out dist);
        Ok(pen && Near(dir, Vector3.up, 0.01f) && Near(dist, 0.7f, 0.01f), "ComputePenetration uses the given pose of B");

        // ---- kinematic MovePosition ----
        var plat = Box("Platform", new Vector3(0, 3, 10), new Vector3(2, 0.2f, 2));
        var platRb = plat.AddComponent<Rigidbody>();
        platRb.isKinematic = true;
        Run(1);
        platRb.MovePosition(new Vector3(1, 3, 10));
        Ok(Near(platRb.position, new Vector3(0, 3, 10)), "MovePosition waits for the step");
        Run(1);
        Ok(Near(platRb.position, new Vector3(1, 3, 10)) && Near(plat.transform.position, new Vector3(1, 3, 10)), $"kinematic MovePosition arrives ({S(platRb.position)})");
        Run(5);
        Ok(Near(platRb.position, new Vector3(1, 3, 10)), "kinematic body stops after MovePosition");
        // kinematic pushes a dynamic box
        var pushed = Box("Pushed", new Vector3(3, 1.0f, 10), Vector3.one);
        var pushedRb = pushed.AddComponent<Rigidbody>();
        var pusher = Box("Pusher", new Vector3(1, 1.1f, 10), new Vector3(1, 1, 1));
        var pusherRb = pusher.AddComponent<Rigidbody>();
        pusherRb.isKinematic = true;
        Run(20);
        for (int i = 0; i < 60; i++) { pusherRb.MovePosition(pusherRb.position + new Vector3(2f / 60f, 0, 0)); Run(1); }
        Ok(pushed.transform.position.x > 3.5f, $"kinematic MovePosition pushes a dynamic box (x {pushed.transform.position.x:F2})");
        // transform moves of a kinematic body teleport it (no autoSync for queries until the step)
        pusher.transform.position = new Vector3(-10, 1.1f, 10);
        Run(1);
        Ok(Near(pusherRb.position, new Vector3(-10, 1.1f, 10)), "moving a kinematic transform syncs at the step");

        // ---- compound: two child boxes under one rigidbody ----
        var comp = new GameObject("Compound");
        comp.transform.position = new Vector3(-10, 5, -10);
        var compRb = comp.AddComponent<Rigidbody>();
        compRb.isKinematic = true;
        var c1 = new GameObject("Left"); c1.transform.SetParent(comp.transform, false); c1.transform.localPosition = new Vector3(-1, 0, 0);
        var b1 = c1.AddComponent<BoxCollider>();
        var c2 = new GameObject("Right"); c2.transform.SetParent(comp.transform, false); c2.transform.localPosition = new Vector3(1, 0, 0);
        var b2 = c2.AddComponent<BoxCollider>();
        var c3 = new GameObject("Middle"); c3.transform.SetParent(comp.transform, false); c3.transform.localPosition = new Vector3(0, 0, 2);
        var b3 = c3.AddComponent<SphereCollider>();
        Ok(Physics.Raycast(new Vector3(-11, 10, -10), Vector3.down, out hit, 100f) && (object)hit.collider == b1, "compound: left child hit");
        Ok(Physics.Raycast(new Vector3(-9, 10, -10), Vector3.down, out hit, 100f) && (object)hit.collider == b2, "compound: right child hit");
        Ok(Physics.Raycast(new Vector3(-10, 10, -8), Vector3.down, out hit, 100f) && (object)hit.collider == b3 && Near(hit.distance, 4.5f, 0.01f), "compound: third child hit");
        Ok(b1.attachedRigidbody == compRb && hit.rigidbody == compRb && hit.transform == comp.transform, "compound attachedRigidbody / hit.transform");
        Ok(Near(b2.bounds.center, new Vector3(-9, 5, -10)), "compound child bounds");

        // ---- disable / enable / destroy ----
        wall.GetComponent<BoxCollider>().enabled = false;
        Ok(!Physics.SphereCast(new Vector3(5, 3, 0), 0.5f, Vector3.right, out hit, 10f), "disabled collider not hit");
        wall.GetComponent<BoxCollider>().enabled = true;
        Ok(Physics.SphereCast(new Vector3(5, 3, 0), 0.5f, Vector3.right, out hit, 10f), "re-enabled collider hit");
        wall.SetActive(false);
        Ok(!Physics.SphereCast(new Vector3(5, 3, 0), 0.5f, Vector3.right, out hit, 10f), "inactive GameObject not hit");
        wall.SetActive(true);
        Object.DestroyImmediate(wall);
        Ok(!Physics.SphereCast(new Vector3(5, 3, 0), 0.5f, Vector3.right, out hit, 10f), "destroyed collider not hit");
        // size change rebuilds
        layered.GetComponent<BoxCollider>().size = new Vector3(4, 1, 4);
        Ok(Physics.Raycast(new Vector3(7.5f, 10, 6), Vector3.down, out hit, 100f) && hit.collider.gameObject == layered, "size change rebuilds the shape");
        // static collider moved by its transform: seen after SyncTransforms
        layered.transform.position = new Vector3(6, 2, 16);
        Physics.SyncTransforms();
        Ok(Physics.Raycast(new Vector3(6, 10, 16), Vector3.down, out hit, 100f) && hit.collider.gameObject == layered, "moved static collider after SyncTransforms");

        // ---- mesh collider ----
        var quad = new Mesh();
        meshes[quad] = (new[] { new Vector3(-1, 0, -1), new Vector3(-1, 0, 1), new Vector3(1, 0, 1), new Vector3(1, 0, -1) }, new[] { 0, 1, 2, 0, 2, 3 }, 1);
        var mgo = new GameObject("Quad");
        mgo.transform.position = new Vector3(15, 4, 15);
        mgo.AddComponent<MeshCollider>().sharedMesh = quad;
        Ok(Physics.Raycast(new Vector3(15, 10, 15), Vector3.down, out hit, 100f) && hit.collider is MeshCollider && Near(hit.normal, Vector3.up) && Near(hit.distance, 6f), "mesh: front face hit from above (Unity winding)");
        Ok(!Physics.Raycast(new Vector3(15, 3, 15), Vector3.up, out hit, 100f) || !(hit.collider is MeshCollider), "mesh: back face not hit from below");
        // NonAlloc results are unsorted (as in Unity): find the quad's hit
        n = Physics.BoxCastNonAlloc(new Vector3(15, 8, 15), new Vector3(0.3f, 0.3f, 0.3f), Vector3.down, rh, Quaternion.identity, 10f);
        int qi = -1;
        for (int i = 0; i < n; i++) if (rh[i].collider is MeshCollider) qi = i;
        Ok(qi >= 0 && Near(rh[qi].normal, Vector3.up) && Near(rh[qi].distance, 3.7f), "mesh: box cast hits the quad with its face normal");
        n = Physics.SphereCastNonAlloc(new Vector3(15, 8, 15), 0.3f, Vector3.down, rh, 10f);
        qi = -1;
        for (int i = 0; i < n; i++) if (rh[i].collider is MeshCollider) qi = i;
        Ok(qi >= 0 && Near(rh[qi].normal, Vector3.up) && Near(rh[qi].distance, 3.7f), "mesh: sphere cast hits the quad");
        var hullGo = new GameObject("Hull");
        hullGo.transform.position = new Vector3(15, 4, -15);
        var cube = new Mesh();
        var cv = new List<Vector3>();
        for (int i = 0; i < 8; i++) cv.Add(new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2 & 1) * 2 - 1) * 0.5f);
        meshes[cube] = (cv.ToArray(), new[] { 0, 1, 2 }, 1);
        var hull = hullGo.AddComponent<MeshCollider>();
        hull.convex = true; hull.sharedMesh = cube;
        Ok(Physics.Raycast(new Vector3(15, 10, -15), Vector3.down, out hit, 100f) && (object)hit.collider == hull && Near(hit.distance, 5.5f, 0.01f), $"convex mesh hit ({hit.distance})");
        Ok(Near(hull.ClosestPoint(new Vector3(15, 10, -15)), new Vector3(15, 4.5f, -15), 0.02f), "convex mesh ClosestPoint");

        // ---- terrain ----
        var td = new TerrainData();
        int res = 33;
        var heights = new float[res, res];
        for (int y = 0; y < res; y++) for (int x = 0; x < res; x++) heights[y, x] = x / (float)(res - 1);   // ramp along x: 0..1
        terrains[td] = (res, new Vector3(64, 10, 64), heights, 1, default);
        var tgo = new GameObject("Terrain");
        tgo.transform.position = new Vector3(100, 0, 100);
        var tc = tgo.AddComponent<TerrainCollider>();
        tc.terrainData = td;
        Ok(Physics.Raycast(new Vector3(132, 50, 132), Vector3.down, out hit, 100f) && (object)hit.collider == tc && Near(hit.point.y, 5f, 0.01f), $"terrain height (y {hit.point.y})");
        Ok(Near(hit.normal, new Vector3(-10, 64, 0).normalized, 0.01f), $"terrain normal {S(hit.normal)}");
        // edit a region in place
        for (int y = 10; y <= 20; y++) for (int x = 10; x <= 20; x++) heights[y, x] = 0.9f;
        terrains[td] = (res, new Vector3(64, 10, 64), heights, 2, new RectInt(10, 10, 11, 11));
        Run(1);
        Ok(Physics.Raycast(new Vector3(130, 50, 130), Vector3.down, out hit, 100f) && Near(hit.point.y, 9f, 0.01f), $"terrain region edit picked up (y {hit.point.y})");
        n = Physics.SphereCastNonAlloc(new Vector3(140, 50, 101), 0.3f, Vector3.down, rh, 100f);
        Ok(n == 1 && (object)rh[0].collider == tc, "sphere cast on terrain");
        // a big terrain across tiles
        var td2 = new TerrainData();
        int res2 = 513;
        var h2 = new float[res2, res2];
        for (int y = 0; y < res2; y++) for (int x = 0; x < res2; x++) h2[y, x] = 0.25f + 0.1f * MathF.Sin(x * 0.05f) * MathF.Cos(y * 0.05f);
        terrains[td2] = (res2, new Vector3(1024, 100, 1024), h2, 1, default);
        var sw = Stopwatch.StartNew();
        var tgo2 = new GameObject("Big Terrain");
        tgo2.transform.position = new Vector3(-2000, -50, -2000);
        tgo2.AddComponent<TerrainCollider>().terrainData = td2;
        Physics.SyncTransforms();
        Console.WriteLine($"513² terrain built in {sw.ElapsedMilliseconds} ms");
        int tx = 300, ty = 200;
        float expect = -50 + 100 * h2[ty, tx];
        Ok(Physics.Raycast(new Vector3(-2000 + tx * 2f, 500, -2000 + ty * 2f), Vector3.down, out hit, 1000f) && Near(hit.point.y, expect, 0.02f), $"513² terrain sample height ({hit.point.y} vs {expect})");
        for (int y = 255; y <= 260; y++) for (int x = 255; x <= 260; x++) h2[y, x] = 0.9f;
        sw.Restart();
        PhysicsTerrainSource.HeightsChanged(td2, new RectInt(255, 255, 6, 6));
        terrains[td2] = (res2, new Vector3(1024, 100, 1024), h2, 2, new RectInt(255, 255, 6, 6));
        Run(1);
        Console.WriteLine($"terrain brush region rebuilt in {sw.Elapsed.TotalMilliseconds:F2} ms (incl. one frame)");
        Ok(Physics.Raycast(new Vector3(-2000 + 257 * 2f, 500, -2000 + 257 * 2f), Vector3.down, out hit, 1000f) && Near(hit.point.y, 40f, 0.02f), "513² terrain edit at a tile seam");

        // several strokes between steps (version jumps by 3), reported through HeightsChanged
        for (int k = 0; k < 3; k++)
        {
            int cx = 100 + k * 150;
            for (int y = 400; y <= 402; y++) for (int x = cx; x <= cx + 2; x++) h2[y, x] = 0.05f;
            PhysicsTerrainSource.HeightsChanged(td2, new RectInt(cx, 400, 3, 3));
        }
        terrains[td2] = (res2, new Vector3(1024, 100, 1024), h2, 5, new RectInt(400, 400, 3, 3));
        Run(1);
        bool allStrokes = true;
        for (int k = 0; k < 3; k++)
            allStrokes &= Physics.Raycast(new Vector3(-2000 + (101 + k * 150) * 2f, 500, -2000 + 401 * 2f), Vector3.down, out hit, 1000f) && Near(hit.point.y, -45f, 0.02f);
        Ok(allStrokes, "several reported terrain strokes between steps all picked up");

        // ---- IgnoreCollision ----
        var a = Box("A", new Vector3(20, 1.0f, -20), Vector3.one);
        var bGo = Box("B", new Vector3(20, 4, -20), Vector3.one);
        var bRb = bGo.AddComponent<Rigidbody>();
        Physics.IgnoreCollision(a.GetComponent<Collider>(), bGo.GetComponent<Collider>());
        Ok(Physics.GetIgnoreCollision(a.GetComponent<Collider>(), bGo.GetComponent<Collider>()), "GetIgnoreCollision");
        Run(90);
        Ok(bGo.transform.position.y < 1.2f, $"IgnoreCollision: B falls through A (y {bGo.transform.position.y:F2})");
        // ignore layer collision
        Physics.IgnoreLayerCollision(0, 9);
        var cGo = Box("C", new Vector3(25, 4, -20), Vector3.one, layer: 9);
        cGo.AddComponent<Rigidbody>();
        Run(120);
        Ok(cGo.transform.position.y < -5f, $"IgnoreLayerCollision: layer 9 falls through layer 0 (y {cGo.transform.position.y:F2})");
        Ok(Physics.GetIgnoreLayerCollision(9, 0), "GetIgnoreLayerCollision symmetric");

        // ---- rigidbody API ----
        var body = new GameObject("Body");
        body.transform.position = new Vector3(-20, 1.0f, 20);
        var bc = body.AddComponent<BoxCollider>();
        bc.size = new Vector3(1, 1, 1);
        var brb = body.AddComponent<Rigidbody>();
        brb.constraints = RigidbodyConstraints.FreezeRotation;
        Run(30);
        brb.linearVelocity = new Vector3(0, 5, 0);
        Ok(Near(brb.linearVelocity, new Vector3(0, 5, 0)), "linearVelocity set/get");
        Run(1);
        Ok(brb.linearVelocity.y < 5f && brb.linearVelocity.y > 4.6f, $"gravity acts ({brb.linearVelocity.y})");
        brb.useGravity = false;
        var v0 = brb.linearVelocity;
        Run(1);
        Ok(Near(brb.linearVelocity, v0, 1e-3f), "useGravity=false");
        brb.AddForce(-Physics.gravity, ForceMode.Acceleration);
        brb.useGravity = true;
        Run(1);
        Ok(Near(brb.linearVelocity, v0, 1e-3f), "AddForce(-gravity, Acceleration) cancels gravity for a step");
        brb.mass = 10f;
        brb.AddForce(new Vector3(10, 0, 0), ForceMode.Impulse);
        Run(1);
        Ok(Near(brb.linearVelocity.x, 1f, 0.02f), $"impulse / mass ({brb.linearVelocity.x})");
        brb.AddTorque(new Vector3(0, 100, 0), ForceMode.Impulse);
        Run(1);
        Ok(brb.angularVelocity.magnitude < 1e-3f, "FreezeRotation keeps it from turning");
        brb.position = new Vector3(-20, 10, 20);
        Ok(Near(brb.position, new Vector3(-20, 10, 20)), "rb.position set/get");
        brb.rotation = Quaternion.Euler(0, 90, 0);
        Run(1);
        Ok(Mathf.Abs(Quaternion.Dot(body.transform.rotation, Quaternion.Euler(0, 90, 0))) > 0.9999f, "rb.rotation reaches the transform after a step");
        brb.isKinematic = true;
        var kp = brb.position;
        Run(10);
        Ok(Near(brb.position, kp), "isKinematic stops the body");
        brb.isKinematic = false;
        brb.detectCollisions = false;
        Run(120);
        Ok(brb.position.y < 0f, $"detectCollisions=false falls through the ground ({brb.position.y:F2})");
        brb.detectCollisions = true;
        brb.Sleep();
        Ok(brb.IsSleeping(), "Sleep / IsSleeping");
        brb.WakeUp();
        Ok(!brb.IsSleeping(), "WakeUp");

        // ---- interpolation ----
        var ig = new GameObject("Interp");
        ig.transform.position = new Vector3(30, 30, 30);
        ig.AddComponent<SphereCollider>();
        var irb = ig.AddComponent<Rigidbody>();
        irb.interpolation = RigidbodyInterpolation.Interpolate;
        irb.useGravity = false;
        irb.linearVelocity = new Vector3(6, 0, 0);
        Run(6);
        float simX = irb.position.x;
        PlayerLoop.Frame(1f / 120f);   // half a fixed step: no step, transform half way between the last two steps
        float shown = ig.transform.position.x;
        Ok(shown < simX && shown > simX - 0.1f - 1e-3f, $"interpolated transform lags the body within a step ({shown:F3} vs {simX:F3})");

        // ---- allocation-free queries ----
        for (int i = 0; i < 3; i++)   // warm up caches / JIT
        {
            Physics.RaycastNonAlloc(new Vector3(3, 10, 0), Vector3.down, rh, 100f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Physics.SphereCastNonAlloc(new Vector3(3, 5, 0), 0.25f, Vector3.down, rh, 10f, ~0, QueryTriggerInteraction.Ignore);
            Physics.BoxCastNonAlloc(new Vector3(-3, 5, 0), new Vector3(0.5f, 0.5f, 0.5f), Vector3.down, rh, Quaternion.identity, 10f, ~0, QueryTriggerInteraction.Ignore);
            Physics.OverlapBoxNonAlloc(new Vector3(0, 1, 0), new Vector3(0.3f, 0.3f, 0.3f), cols, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
            Physics.OverlapSphereNonAlloc(new Vector3(3, 0.6f, 0), 0.2f, cols, ~0, QueryTriggerInteraction.Collide);
            Physics.Raycast(new Vector3(3, 10, 0), Vector3.down, out hit, 100f);
            Physics.ComputePenetration(cap, new Vector3(5, 0.8f, 5), Quaternion.identity, col, ground.transform.position, ground.transform.rotation, out dir, out dist);
            Run(2);
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            Physics.RaycastNonAlloc(new Vector3(3, 10, 0), Vector3.down, rh, 100f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Physics.SphereCastNonAlloc(new Vector3(3, 5, 0), 0.25f, Vector3.down, rh, 10f, ~0, QueryTriggerInteraction.Ignore);
            Physics.BoxCastNonAlloc(new Vector3(-3, 5, 0), new Vector3(0.5f, 0.5f, 0.5f), Vector3.down, rh, Quaternion.identity, 10f, ~0, QueryTriggerInteraction.Ignore);
            Physics.OverlapBoxNonAlloc(new Vector3(0, 1, 0), new Vector3(0.3f, 0.3f, 0.3f), cols, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
            Physics.OverlapSphereNonAlloc(new Vector3(3, 0.6f, 0), 0.2f, cols, ~0, QueryTriggerInteraction.Collide);
            Physics.Raycast(new Vector3(3, 10, 0), Vector3.down, out hit, 100f);
            Physics.ComputePenetration(cap, new Vector3(5, 0.8f, 5), Quaternion.identity, col, ground.transform.position, ground.transform.rotation, out dir, out dist);
        }
        long queryBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        Run(120);
        long stepBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"allocations: 7000 queries {queryBytes} B, 120 frames {stepBytes} B");
        Ok(queryBytes == 0, "queries don't allocate");
        Ok(stepBytes < 1024, "steps don't allocate");

        // ---- many static colliders (the Overworld has ~2000) ----
        sw.Restart();
        var holder = new GameObject("Many");
        var rng = new System.Random(3);
        for (int i = 0; i < 5000; i++)
        {
            var c = holder.AddComponent<BoxCollider>();
            c.center = new Vector3(rng.Next(-500, 500), rng.Next(0, 20), rng.Next(-500, 500) + 2000);
            c.size = new Vector3(1 + rng.Next(3), 1 + rng.Next(3), 1 + rng.Next(3));
        }
        Physics.SyncTransforms();
        Console.WriteLine($"5000 static boxes registered in {sw.ElapsedMilliseconds} ms");
        Run(2);
        sw.Restart();
        int hits = 0;
        for (int i = 0; i < 10000; i++)
            hits += Physics.RaycastNonAlloc(new Vector3(rng.Next(-500, 500), 50, rng.Next(-500, 500) + 2000), Vector3.down, rh, 100f);
        Console.WriteLine($"10000 raycasts through them: {sw.Elapsed.TotalMilliseconds:F1} ms ({hits} hits)");
        sw.Restart();
        for (int i = 0; i < 10000; i++)
            Physics.BoxCastNonAlloc(new Vector3(rng.Next(-500, 500), 50, rng.Next(-500, 500) + 2000), new Vector3(0.5f, 0.05f, 0.5f), Vector3.down, rh, Quaternion.identity, 100f);
        Console.WriteLine($"10000 box casts: {sw.Elapsed.TotalMilliseconds:F1} ms");
        sw.Restart();
        Run(60);
        Console.WriteLine($"60 frames with ~5000 static + {PhysicsSystems.rbCount} rigidbodies: {sw.Elapsed.TotalMilliseconds:F1} ms");

        Console.WriteLine(fails == 0 ? $"PhysicsCheck: all {checks} checks passed" : $"PhysicsCheck: {fails} of {checks} checks FAILED");
        foreach (var ny in Kettle.Log.NotYetList) Console.WriteLine("  not yet: " + ny);
        return fails == 0 ? 0 : 1;
    }

    static bool attachedRigidbodyCheck(this Rigidbody rb) => rb.GetComponent<Collider>().attachedRigidbody == rb;
}
