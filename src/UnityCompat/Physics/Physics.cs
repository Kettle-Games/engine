using System;
using System.Collections.Generic;
using Kettle.Compat;
using Kettle.Physics;
using JShape = JoltPhysicsSharp.Shape;
using NVec3 = System.Numerics.Vector3;
using NMat = System.Numerics.Matrix4x4;

namespace UnityEngine
{
    /// <summary>
    /// Unity's Physics queries over Jolt. NonAlloc variants don't allocate. Like PhysX: rays don't hit a
    /// collider they start inside or back faces of meshes; sweeps (the All/NonAlloc variants) report colliders
    /// they start in with distance 0, point zero and normal -direction; the single-hit sweeps skip those.
    /// Queries see transforms as of the last simulation step or SyncTransforms (autoSyncTransforms = false),
    /// but colliders added/changed since are included.
    /// </summary>
    public static class Physics
    {
        public const int IgnoreRaycastLayer = 1 << 2;
        public const int DefaultRaycastLayers = ~IgnoreRaycastLayer;
        public const int AllLayers = ~0;
        const float MaxRange = 20000f;   // "infinite" distances (keeps float fractions precise)

        sealed class QueryFilter : IHitFilter
        {
            public int Mask = AllLayers;
            public Collider Only;
            public PhysBody ExcludeBody;
            public bool Accept(object owner, uint subShape)
            {
                var pb = (PhysBody)owner;
                if ((object)pb == ExcludeBody) return false;
                var c = pb.ColliderFor(subShape);
                if ((object)c == null) return false;
                if ((object)Only != null) return (object)c == Only;
                return (Mask & (1 << c.go.layerValue)) != 0;
            }
        }
        static readonly QueryFilter filter = new QueryFilter();
        static readonly List<Collider> overlapScratch = new List<Collider>();
        static readonly List<RaycastHit> hitScratch = new List<RaycastHit>();

        // ---- settings ----
        public static Vector3 gravity
        {
            get { PhysicsSystems.EnsureWorld(); return PhysicsSystems.U(PhysicsSystems.World.Gravity); }
            set { PhysicsSystems.EnsureWorld(); PhysicsSystems.World.Gravity = PhysicsSystems.N(value); }
        }
        public static float defaultContactOffset { get => PhysicsSystems.DefaultContactOffset; set => PhysicsSystems.DefaultContactOffset = value; }
        public static bool queriesHitTriggers { get => PhysicsSystems.QueriesHitTriggers; set => PhysicsSystems.QueriesHitTriggers = value; }
        public static bool queriesHitBackfaces { get => PhysicsSystems.QueriesHitBackfaces; set => PhysicsSystems.QueriesHitBackfaces = value; }
        public static bool autoSyncTransforms { get => PhysicsSystems.AutoSyncTransforms; set => PhysicsSystems.AutoSyncTransforms = value; }
        [Obsolete] public static bool autoSimulation { get => PhysicsSystems.AutoSimulation; set => PhysicsSystems.AutoSimulation = value; }
        public static SimulationMode simulationMode { get => PhysicsSystems.Mode; set => PhysicsSystems.Mode = value; }
        public static float bounceThreshold { get => PhysicsSystems.BounceThreshold; set => PhysicsSystems.BounceThreshold = value; }
        public static float sleepThreshold { get => PhysicsSystems.SleepThreshold; set => PhysicsSystems.SleepThreshold = value; }
        public static float defaultMaxAngularSpeed { get => PhysicsSystems.DefaultMaxAngularSpeed; set => PhysicsSystems.DefaultMaxAngularSpeed = value; }
        public static int defaultSolverIterations { get; set; } = 6;
        public static int defaultSolverVelocityIterations { get; set; } = 1;
        public static bool reuseCollisionCallbacks { get; set; } = true;

        public static void SyncTransforms() { PhysicsSystems.EnsureWorld(); PhysicsSystems.SyncTransforms(); }
        public static void Simulate(float step) => PhysicsSystems.Simulate(step);

        public static void IgnoreLayerCollision(int layer1, int layer2) => IgnoreLayerCollision(layer1, layer2, true);
        public static void IgnoreLayerCollision(int layer1, int layer2, bool ignore)
        {
            PhysicsSystems.EnsureWorld();
            PhysicsSystems.World.SetLayerCollision(layer1, layer2, !ignore);
        }
        public static bool GetIgnoreLayerCollision(int layer1, int layer2) { PhysicsSystems.EnsureWorld(); return !PhysicsSystems.World.GetLayerCollision(layer1, layer2); }
        public static void IgnoreCollision(Collider collider1, Collider collider2) => IgnoreCollision(collider1, collider2, true);
        /// <summary>Works per body pair: ignoring two colliders ignores every collider of their two bodies against each other.</summary>
        public static void IgnoreCollision(Collider collider1, Collider collider2, bool ignore) => PhysicsSystems.SetIgnore(collider1, collider2, ignore);
        public static bool GetIgnoreCollision(Collider collider1, Collider collider2) => PhysicsSystems.GetIgnore(collider1, collider2);

        // ---- plumbing ----
        static PhysicsWorld Prepare(int mask)
        {
            PhysicsSystems.EnsureWorld();
            PhysicsSystems.FlushIfDirty();
            if (PhysicsSystems.AutoSyncTransforms) PhysicsSystems.SyncTransforms();
            filter.Mask = mask; filter.Only = null; filter.ExcludeBody = null;
            return PhysicsSystems.World;
        }
        static bool Triggers(QueryTriggerInteraction q) => q == QueryTriggerInteraction.Collide || (q == QueryTriggerInteraction.UseGlobal && PhysicsSystems.QueriesHitTriggers);
        static float Range(float d) => float.IsPositiveInfinity(d) || d > MaxRange ? MaxRange : d;
        static Collider ColliderOf(in Hit h) => ((PhysBody)h.Owner).ColliderFor(h.SubShape);

        static RaycastHit RayHit(in Hit h, float length) => new RaycastHit
        {
            m_Point = PhysicsSystems.U(h.Point),
            m_Normal = PhysicsSystems.U(h.Normal),
            m_Distance = h.Fraction * length,
            m_Collider = ColliderOf(h),
            m_FaceID = -1,
        };

        static RaycastHit CastHit(in Hit h, float length, Vector3 dir) => h.Fraction <= 0f
            ? new RaycastHit { m_Point = Vector3.zero, m_Normal = -dir, m_Distance = 0f, m_Collider = ColliderOf(h), m_FaceID = -1 }
            : new RaycastHit
            {
                m_Point = PhysicsSystems.U(h.Point),
                m_Normal = CastNormal(h),
                m_Distance = h.Fraction * length,
                m_Collider = ColliderOf(h),
                m_FaceID = -1,
            };

        /// <summary>Sweep normals: the face normal on meshes and terrain (as PhysX reports), the contact normal on convex shapes.</summary>
        static Vector3 CastNormal(in Hit h)
        {
            var c = ColliderOf(h);
            if (c is TerrainCollider || (c is MeshCollider m && !m.m_Convex))
                return PhysicsSystems.U(PhysicsSystems.World.SurfaceNormal(h.Body, h.SubShape, h.Point, h.Normal));
            return PhysicsSystems.U(h.Normal);
        }

        static NMat Pose(Vector3 p, Quaternion r)
        {
            var m = NMat.CreateFromQuaternion(PhysicsSystems.N(r.normalized));
            m.Translation = PhysicsSystems.N(p);
            return m;
        }

        // ---- rays ----
        static int Ray(Vector3 origin, Vector3 direction, float maxDistance, int mask, QueryTriggerInteraction q, Collect mode, out float length, out Vector3 dir)
        {
            var w = Prepare(mask);
            length = Range(maxDistance);
            float mag = direction.magnitude;
            dir = mag > 1e-12f ? direction / mag : Vector3.zero;
            if (mag <= 1e-12f || !(length > 0f)) return 0;
            return w.CastRay(PhysicsSystems.N(origin), PhysicsSystems.N(dir * length), mode, Triggers(q), filter, PhysicsSystems.QueriesHitBackfaces);
        }

        public static bool Raycast(Vector3 origin, Vector3 direction, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => Ray(origin, direction, maxDistance, layerMask, queryTriggerInteraction, Collect.Any, out _, out _) > 0;
        public static bool Raycast(Vector3 origin, Vector3 direction, out RaycastHit hitInfo, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            int n = Ray(origin, direction, maxDistance, layerMask, queryTriggerInteraction, Collect.Closest, out float len, out _);
            hitInfo = n > 0 ? RayHit(PhysicsSystems.World.Hits[0], len) : default;
            return n > 0;
        }
        public static bool Raycast(Ray ray, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => Raycast(ray.origin, ray.direction, maxDistance, layerMask, queryTriggerInteraction);
        public static bool Raycast(Ray ray, out RaycastHit hitInfo, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => Raycast(ray.origin, ray.direction, out hitInfo, maxDistance, layerMask, queryTriggerInteraction);

        public static bool Linecast(Vector3 start, Vector3 end, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            var d = end - start;
            return Raycast(start, d, d.magnitude, layerMask, queryTriggerInteraction);
        }
        public static bool Linecast(Vector3 start, Vector3 end, out RaycastHit hitInfo, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            var d = end - start;
            return Raycast(start, d, out hitInfo, d.magnitude, layerMask, queryTriggerInteraction);
        }

        public static int RaycastNonAlloc(Vector3 origin, Vector3 direction, RaycastHit[] results, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            int n = Ray(origin, direction, maxDistance, layerMask, queryTriggerInteraction, Collect.All, out float len, out _);
            return RayHitsInto(results, n, len);
        }
        public static int RaycastNonAlloc(Ray ray, RaycastHit[] results, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => RaycastNonAlloc(ray.origin, ray.direction, results, maxDistance, layerMask, queryTriggerInteraction);
        public static RaycastHit[] RaycastAll(Vector3 origin, Vector3 direction, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            int n = Ray(origin, direction, maxDistance, layerMask, queryTriggerInteraction, Collect.All, out float len, out _);
            var tmp = new RaycastHit[n];
            int k = RayHitsInto(tmp, n, len);
            if (k == n) return tmp;
            var r = new RaycastHit[k];
            Array.Copy(tmp, r, k);
            return r;
        }
        public static RaycastHit[] RaycastAll(Ray ray, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => RaycastAll(ray.origin, ray.direction, maxDistance, layerMask, queryTriggerInteraction);

        /// <summary>One hit per collider (the nearest), like PhysX: a ray through a mesh can cross several triangles.</summary>
        static int RayHitsInto(RaycastHit[] results, int n, float len)
        {
            var hits = PhysicsSystems.World.Hits;
            int k = 0;
            for (int i = 0; i < n; i++)
            {
                var c = ColliderOf(hits[i]);
                float d = hits[i].Fraction * len;
                int j = 0;
                for (; j < k; j++) if ((object)results[j].m_Collider == c) break;
                if (j < k) { if (d < results[j].m_Distance) results[j] = RayHit(hits[i], len); continue; }
                if (k < results.Length) results[k++] = RayHit(hits[i], len);
            }
            return k;
        }

        internal static bool RaycastCollider(Collider c, Ray ray, out RaycastHit hitInfo, float maxDistance)
        {
            hitInfo = default;
            if (!c.live) return false;
            var w = Prepare(AllLayers);
            filter.Only = c;
            float len = Range(maxDistance);
            var dir = ray.direction;
            if (dir.sqrMagnitude < 1e-24f || !(len > 0f)) return false;
            int n = w.CastRay(PhysicsSystems.N(ray.origin), PhysicsSystems.N(dir * len), Collect.Closest, true, filter, PhysicsSystems.QueriesHitBackfaces, allLayers: true);
            filter.Only = null;
            if (n == 0) return false;
            hitInfo = RayHit(w.Hits[0], len);
            return true;
        }

        // ---- sweeps ----
        static int Cast(JShape shape, Vector3 at, Quaternion rot, Vector3 direction, float maxDistance, int mask, QueryTriggerInteraction q, Collect mode, bool skipInitial, out float length, out Vector3 dir)
        {
            var w = Prepare(mask);
            length = Range(maxDistance);
            float mag = direction.magnitude;
            dir = mag > 1e-12f ? direction / mag : Vector3.zero;
            if (mag <= 1e-12f || length < 0f) return 0;
            return w.CastShape(shape, Pose(at, rot), PhysicsSystems.N(dir * length), mode, Triggers(q), filter, skipInitial);
        }

        static bool CastOne(JShape shape, Vector3 at, Quaternion rot, Vector3 direction, out RaycastHit hitInfo, float maxDistance, int mask, QueryTriggerInteraction q)
        {
            int n = Cast(shape, at, rot, direction, maxDistance, mask, q, Collect.Closest, true, out float len, out var dir);
            hitInfo = n > 0 ? CastHit(PhysicsSystems.World.Hits[0], len, dir) : default;
            return n > 0;
        }
        static int CastNonAlloc(JShape shape, Vector3 at, Quaternion rot, Vector3 direction, RaycastHit[] results, float maxDistance, int mask, QueryTriggerInteraction q)
        {
            int n = Cast(shape, at, rot, direction, maxDistance, mask, q, Collect.All, false, out float len, out var dir);
            return CastNonAllocFromHits(results, n, len, dir);
        }
        static RaycastHit[] CastAll(JShape shape, Vector3 at, Quaternion rot, Vector3 direction, float maxDistance, int mask, QueryTriggerInteraction q)
        {
            int n = Cast(shape, at, rot, direction, maxDistance, mask, q, Collect.All, false, out float len, out var dir);
            var tmp = new RaycastHit[n];
            int k = CastNonAllocFromHits(tmp, n, len, dir);
            if (k == n) return tmp;
            var r = new RaycastHit[k];
            Array.Copy(tmp, r, k);
            return r;
        }
        static int CastNonAllocFromHits(RaycastHit[] results, int n, float len, Vector3 dir)
        {
            var hits = PhysicsSystems.World.Hits;
            int k = 0;
            for (int i = 0; i < n; i++)
            {
                if (Seen(results, k, ColliderOf(hits[i]), hits[i], len, dir)) continue;
                if (k < results.Length) results[k++] = CastHit(hits[i], len, dir);
            }
            return k;
        }
        /// <summary>One hit per collider (a mesh can report several triangles): keeps the nearest.</summary>
        static bool Seen(RaycastHit[] results, int count, Collider c, in Hit h, float len, Vector3 dir)
        {
            for (int j = 0; j < count; j++)
            {
                if ((object)results[j].m_Collider != c) continue;
                float d = h.Fraction <= 0f ? 0f : h.Fraction * len;
                if (d < results[j].m_Distance) results[j] = CastHit(h, len, dir);
                return true;
            }
            return false;
        }

        public static bool SphereCast(Vector3 origin, float radius, Vector3 direction, out RaycastHit hitInfo, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => CastOne(QueryShapes.Sphere(radius), origin, Quaternion.identity, direction, out hitInfo, maxDistance, layerMask, queryTriggerInteraction);
        public static bool SphereCast(Ray ray, float radius, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => SphereCast(ray.origin, radius, ray.direction, out _, maxDistance, layerMask, queryTriggerInteraction);
        public static bool SphereCast(Ray ray, float radius, out RaycastHit hitInfo, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => SphereCast(ray.origin, radius, ray.direction, out hitInfo, maxDistance, layerMask, queryTriggerInteraction);
        public static int SphereCastNonAlloc(Vector3 origin, float radius, Vector3 direction, RaycastHit[] results, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => CastNonAlloc(QueryShapes.Sphere(radius), origin, Quaternion.identity, direction, results, maxDistance, layerMask, queryTriggerInteraction);
        public static int SphereCastNonAlloc(Ray ray, float radius, RaycastHit[] results, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => SphereCastNonAlloc(ray.origin, radius, ray.direction, results, maxDistance, layerMask, queryTriggerInteraction);
        public static RaycastHit[] SphereCastAll(Vector3 origin, float radius, Vector3 direction, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => CastAll(QueryShapes.Sphere(radius), origin, Quaternion.identity, direction, maxDistance, layerMask, queryTriggerInteraction);
        public static RaycastHit[] SphereCastAll(Ray ray, float radius, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => SphereCastAll(ray.origin, radius, ray.direction, maxDistance, layerMask, queryTriggerInteraction);

        public static bool BoxCast(Vector3 center, Vector3 halfExtents, Vector3 direction) => BoxCast(center, halfExtents, direction, out _, Quaternion.identity);
        public static bool BoxCast(Vector3 center, Vector3 halfExtents, Vector3 direction, Quaternion orientation, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => BoxCast(center, halfExtents, direction, out _, orientation, maxDistance, layerMask, queryTriggerInteraction);
        public static bool BoxCast(Vector3 center, Vector3 halfExtents, Vector3 direction, out RaycastHit hitInfo) => BoxCast(center, halfExtents, direction, out hitInfo, Quaternion.identity);
        public static bool BoxCast(Vector3 center, Vector3 halfExtents, Vector3 direction, out RaycastHit hitInfo, Quaternion orientation, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => CastOne(QueryShapes.Box(PhysicsSystems.N(halfExtents)), center, orientation, direction, out hitInfo, maxDistance, layerMask, queryTriggerInteraction);
        public static int BoxCastNonAlloc(Vector3 center, Vector3 halfExtents, Vector3 direction, RaycastHit[] results) => BoxCastNonAlloc(center, halfExtents, direction, results, Quaternion.identity);
        public static int BoxCastNonAlloc(Vector3 center, Vector3 halfExtents, Vector3 direction, RaycastHit[] results, Quaternion orientation, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => CastNonAlloc(QueryShapes.Box(PhysicsSystems.N(halfExtents)), center, orientation, direction, results, maxDistance, layerMask, queryTriggerInteraction);
        public static RaycastHit[] BoxCastAll(Vector3 center, Vector3 halfExtents, Vector3 direction, Quaternion orientation = default, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => CastAll(QueryShapes.Box(PhysicsSystems.N(halfExtents)), center, orientation.w == 0 && orientation.x == 0 && orientation.y == 0 && orientation.z == 0 ? Quaternion.identity : orientation, direction, maxDistance, layerMask, queryTriggerInteraction);

        static JShape CapsuleShape(Vector3 p1, Vector3 p2, float radius, out Vector3 center, out Quaternion rot)
        {
            center = (p1 + p2) * 0.5f;
            var axis = p2 - p1;
            float len = axis.magnitude;
            rot = len > 1e-6f ? Quaternion.FromToRotation(Vector3.up, axis / len) : Quaternion.identity;
            return QueryShapes.CapsuleY(len * 0.5f, radius);
        }
        public static bool CapsuleCast(Vector3 point1, Vector3 point2, float radius, Vector3 direction, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => CapsuleCast(point1, point2, radius, direction, out _, maxDistance, layerMask, queryTriggerInteraction);
        public static bool CapsuleCast(Vector3 point1, Vector3 point2, float radius, Vector3 direction, out RaycastHit hitInfo, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            var s = CapsuleShape(point1, point2, radius, out var c, out var r);
            return CastOne(s, c, r, direction, out hitInfo, maxDistance, layerMask, queryTriggerInteraction);
        }
        public static int CapsuleCastNonAlloc(Vector3 point1, Vector3 point2, float radius, Vector3 direction, RaycastHit[] results, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            var s = CapsuleShape(point1, point2, radius, out var c, out var r);
            return CastNonAlloc(s, c, r, direction, results, maxDistance, layerMask, queryTriggerInteraction);
        }
        public static RaycastHit[] CapsuleCastAll(Vector3 point1, Vector3 point2, float radius, Vector3 direction, float maxDistance = float.PositiveInfinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            var s = CapsuleShape(point1, point2, radius, out var c, out var r);
            return CastAll(s, c, r, direction, maxDistance, layerMask, queryTriggerInteraction);
        }

        internal static bool SweepRigidbody(Rigidbody rb, Vector3 direction, out RaycastHit hitInfo, float maxDistance, QueryTriggerInteraction q)
        {
            hitInfo = default;
            var w = Prepare(AllLayers);
            var pb = rb.body;
            if (pb == null || !pb.id.IsValid) return false;
            var shape = w.ShapeOf(pb.id);
            filter.ExcludeBody = pb;
            var start = Pose(pb.simPos, pb.simRot);
            var com = shape.CenterOfMass;
            start.Translation = start.Translation + NVec3.Transform(com, PhysicsSystems.N(pb.simRot));
            float len = Range(maxDistance);
            float mag = direction.magnitude;
            if (mag < 1e-12f) return false;
            var dir = direction / mag;
            int n = w.CastShape(shape, start, PhysicsSystems.N(dir * len), Collect.Closest, Triggers(q), filter, true);
            filter.ExcludeBody = null;
            if (n == 0) return false;
            hitInfo = CastHit(w.Hits[0], len, dir);
            return true;
        }

        // ---- overlaps ----
        static int Overlap(JShape shape, Vector3 at, Quaternion rot, int mask, QueryTriggerInteraction q, Collect mode)
        {
            var w = Prepare(mask);
            return w.CollideShape(shape, NVec3.One, Pose(at, rot), mode, Triggers(q), filter);
        }
        static int OverlapInto(Collider[] results, int n)
        {
            var hits = PhysicsSystems.World.Hits;
            int k = 0;
            for (int i = 0; i < n && k < results.Length; i++)
            {
                var c = ColliderOf(hits[i]);
                bool dup = false;
                for (int j = 0; j < k; j++) if ((object)results[j] == c) { dup = true; break; }
                if (!dup) results[k++] = c;
            }
            return k;
        }
        static Collider[] OverlapArray(int n)
        {
            overlapScratch.Clear();
            var hits = PhysicsSystems.World.Hits;
            for (int i = 0; i < n; i++) { var c = ColliderOf(hits[i]); if (!overlapScratch.Contains(c)) overlapScratch.Add(c); }
            return overlapScratch.ToArray();
        }

        public static Collider[] OverlapSphere(Vector3 position, float radius, int layerMask = AllLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => OverlapArray(Overlap(QueryShapes.Sphere(radius), position, Quaternion.identity, layerMask, queryTriggerInteraction, Collect.All));
        public static int OverlapSphereNonAlloc(Vector3 position, float radius, Collider[] results, int layerMask = AllLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => OverlapInto(results, Overlap(QueryShapes.Sphere(radius), position, Quaternion.identity, layerMask, queryTriggerInteraction, Collect.All));
        public static bool CheckSphere(Vector3 position, float radius, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => Overlap(QueryShapes.Sphere(radius), position, Quaternion.identity, layerMask, queryTriggerInteraction, Collect.Any) > 0;

        public static Collider[] OverlapBox(Vector3 center, Vector3 halfExtents, Quaternion orientation = default, int layerMask = AllLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => OverlapArray(Overlap(QueryShapes.Box(PhysicsSystems.N(halfExtents)), center, Fix(orientation), layerMask, queryTriggerInteraction, Collect.All));
        public static int OverlapBoxNonAlloc(Vector3 center, Vector3 halfExtents, Collider[] results) => OverlapBoxNonAlloc(center, halfExtents, results, Quaternion.identity);
        public static int OverlapBoxNonAlloc(Vector3 center, Vector3 halfExtents, Collider[] results, Quaternion orientation, int layerMask = AllLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => OverlapInto(results, Overlap(QueryShapes.Box(PhysicsSystems.N(halfExtents)), center, Fix(orientation), layerMask, queryTriggerInteraction, Collect.All));
        public static bool CheckBox(Vector3 center, Vector3 halfExtents, Quaternion orientation = default, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => Overlap(QueryShapes.Box(PhysicsSystems.N(halfExtents)), center, Fix(orientation), layerMask, queryTriggerInteraction, Collect.Any) > 0;

        public static Collider[] OverlapCapsule(Vector3 point0, Vector3 point1, float radius, int layerMask = AllLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            var s = CapsuleShape(point0, point1, radius, out var c, out var r);
            return OverlapArray(Overlap(s, c, r, layerMask, queryTriggerInteraction, Collect.All));
        }
        public static int OverlapCapsuleNonAlloc(Vector3 point0, Vector3 point1, float radius, Collider[] results, int layerMask = AllLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            var s = CapsuleShape(point0, point1, radius, out var c, out var r);
            return OverlapInto(results, Overlap(s, c, r, layerMask, queryTriggerInteraction, Collect.All));
        }
        public static bool CheckCapsule(Vector3 start, Vector3 end, float radius, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            var s = CapsuleShape(start, end, radius, out var c, out var r);
            return Overlap(s, c, r, layerMask, queryTriggerInteraction, Collect.Any) > 0;
        }

        static Quaternion Fix(Quaternion q) => q.x == 0 && q.y == 0 && q.z == 0 && q.w == 0 ? Quaternion.identity : q;

        // ---- penetration / closest point ----
        /// <summary>
        /// Collides `shape` (with `shapeScale`), its transform at (pos, rot), against collider `c` only. `pos/rot` are
        /// where c's transform is assumed to be: the query is moved so that c is where physics has it.
        /// </summary>
        internal static int CollideWith(Collider c, JShape shape, NVec3 shapeScale, Vector3 pos, Quaternion rot, float maxSeparation)
        {
            var w = Prepare(AllLayers);
            filter.Only = c;
            var com = shape.CenterOfMass * shapeScale;
            var m = Pose(pos, rot);
            m.Translation = m.Translation + NVec3.Transform(com, PhysicsSystems.N(rot.normalized));
            int n = w.CollideShape(shape, shapeScale, m, Collect.Closest, true, filter, maxSeparation, allLayers: true);
            filter.Only = null;
            return n;
        }

        /// <summary>
        /// The direction and distance to move colliderA (at positionA/rotationA) out of colliderB (at
        /// positionB/rotationB). One of them should be convex. Against a mesh or terrain, the deepest contact.
        /// </summary>
        public static bool ComputePenetration(Collider colliderA, Vector3 positionA, Quaternion rotationA,
            Collider colliderB, Vector3 positionB, Quaternion rotationB, out Vector3 direction, out float distance)
        {
            direction = Vector3.zero; distance = 0f;
            if ((object)colliderA == null || (object)colliderB == null || !colliderB.live) return false;
            PhysicsSystems.EnsureWorld();
            PhysicsSystems.FlushIfDirty();
            if ((object)colliderB.body == null) return false;
            var shapeA = colliderA.localShape;
            if (shapeA == null || !colliderA.bakedScale.Equals(colliderA.transform.lossyScale))
            {
                colliderA.Rebuild();
                shapeA = colliderA.localShape;
                if (shapeA == null) return false;
            }
            // B as physics has it vs as asked: move A by the same difference.
            colliderB.PhysicsPose(out var bPos, out var bRot);
            var delta = bRot * Quaternion.Inverse(rotationB.normalized);
            var aPos = bPos + delta * (positionA - positionB);
            var aRot = delta * rotationA.normalized;
            int n = CollideWith(colliderB, shapeA, NVec3.One, aPos, aRot, 0f);
            if (n == 0) return false;
            ref var h = ref PhysicsSystems.World.Hits[0];
            if (!(h.Depth > 1e-6f)) return false;
            var axis = PhysicsSystems.U(h.Axis);
            float len = axis.magnitude;
            if (len < 1e-9f) return false;
            direction = Quaternion.Inverse(delta) * (-axis / len);
            distance = h.Depth;
            return true;
        }

        /// <summary>Closest point on `collider` (posed at position/rotation) to `point`.</summary>
        public static Vector3 ClosestPoint(Vector3 point, Collider collider, Vector3 position, Quaternion rotation)
        {
            if ((object)collider == null || !collider.live) return point;
            PhysicsSystems.EnsureWorld();
            PhysicsSystems.FlushIfDirty();
            if ((object)collider.body == null) return point;
            if (collider is BoxCollider || collider is SphereCollider || collider is CapsuleCollider)
                return collider.ClosestPointAt(point, position, rotation.normalized);
            collider.PhysicsPose(out var cPos, out var cRot);
            var delta = cRot * Quaternion.Inverse(rotation.normalized);
            var p = cPos + delta * (point - position);
            var r = collider.ClosestPoint(p);
            return position + Quaternion.Inverse(delta) * (r - cPos);
        }
    }
}
