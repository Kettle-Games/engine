using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using JoltPhysicsSharp;
using Kettle.Physics;
using UnityEngine;
using NVec3 = System.Numerics.Vector3;
using NQuat = System.Numerics.Quaternion;

namespace Kettle.Compat
{
    /// <summary>One Jolt body: a rigidbody (all its solid colliders), a lone static/trigger collider, or a terrain tile.</summary>
    internal sealed class PhysBody
    {
        public BodyID id = BodyID.Invalid;
        public Rigidbody rb;                 // rigidbody body (parts = rb.parts)
        public Collider single;              // lone collider (static or trigger)
        public TerrainCollider terrain;      // terrain tile (tile index below)
        public int tile = -1;
        public int bits;                     // compound child-index bits in a SubShapeID
        public Transform t;                  // whose pose the body follows
        public int version = -1;             // t.version at the last sync / write
        public Vector3 lastPos; public Quaternion lastRot = Quaternion.identity;   // t's pose at the last sync / write
        public Vector3 simPos; public Quaternion simRot = Quaternion.identity;     // the body's pose
        public Vector3 prevPos; public Quaternion prevRot = Quaternion.identity;   // before the last step (interpolation)
        public bool movedKinematic, interpolatedWrite;
        public int listIndex = -1, rbListIndex = -1;
        public int subGroup = -1;

        public Collider ColliderFor(uint subShape)
        {
            if ((object)single != null) return single;
            if ((object)terrain != null) return terrain;
            var parts = rb?.parts;
            if (parts == null || parts.Count == 0) return null;
            int i = bits == 0 ? 0 : (int)(subShape & ((1u << bits) - 1));
            return i < parts.Count ? parts[i] : null;
        }
    }

    /// <summary>
    /// The physics world behind the compat layer: collider/rigidbody registration, deferred rebuilds, transform
    /// sync (Unity's autoSyncTransforms = false: before each step, and on Physics.SyncTransforms), the fixed
    /// step, write-back, and per-frame interpolation. Call Init() once at startup.
    /// </summary>
    public static class PhysicsSystems
    {
        public static PhysicsWorld World;
        public static bool QueriesHitTriggers = true, QueriesHitBackfaces, AutoSyncTransforms, AutoSimulation = true;
        public static float DefaultContactOffset = 0.01f, DefaultMaxAngularSpeed = 50f, BounceThreshold = 2f, SleepThreshold = 0.005f;
        public static SimulationMode Mode = SimulationMode.FixedUpdate;

        static bool hooked;
        internal static bool anyDirty;
        static readonly List<Collider> dirtyColliders = new List<Collider>();
        static readonly List<Rigidbody> dirtyRbs = new List<Rigidbody>();
        static readonly List<Collider> colScratch = new List<Collider>();
        static readonly List<Rigidbody> rbScratch = new List<Rigidbody>();
        static readonly List<Rigidbody> rbBuild = new List<Rigidbody>();
        internal static readonly List<PhysBody> bodies = new List<PhysBody>();
        internal static readonly List<PhysBody> rbBodies = new List<PhysBody>();
        static readonly List<TerrainCollider> terrains = new List<TerrainCollider>();
        static readonly List<(Shape, NVec3, NQuat)> partScratch = new List<(Shape, NVec3, NQuat)>();

        /// <summary>Jolt bodies (static colliders, terrain tiles, rigidbodies) and rigidbodies alone.</summary>
        public static int bodyCount => bodies.Count;
        public static int rbCount => rbBodies.Count;

        // ---- conversions ----
        public static NVec3 N(Vector3 v) => new NVec3(v.x, v.y, v.z);
        public static NQuat N(Quaternion q) => new NQuat(q.x, q.y, q.z, q.w);
        public static Vector3 U(NVec3 v) => new Vector3(v.X, v.Y, v.Z);
        public static Quaternion U(NQuat q) => new Quaternion(q.X, q.Y, q.Z, q.W);

        // ---- startup ----
        /// <summary>Creates the world, reads ProjectSettings (DynamicsManager, TagManager) and hooks the player loop.</summary>
        public static void Init() => Init(Engine.ProjectRoot);
        public static void Init(string projectRoot)
        {
            EnsureWorld();
            if (!string.IsNullOrEmpty(projectRoot))
            {
                try { ReadDynamicsManager(Path.Combine(projectRoot, "ProjectSettings", "DynamicsManager.asset")); }
                catch (Exception e) { Log.Exception(e, "DynamicsManager.asset"); }
                try { ReadTagManager(Path.Combine(projectRoot, "ProjectSettings", "TagManager.asset")); }
                catch (Exception e) { Log.Exception(e, "TagManager.asset"); }
            }
            if (!hooked)
            {
                hooked = true;
                PlayerLoop.BeforeFixedUpdate += BeforeFixedUpdate;
                PlayerLoop.PhysicsStep += PhysicsStep;
                PlayerLoop.EarlyUpdate += Interpolate;
            }
        }

        internal static void EnsureWorld()
        {
            if (World == null) World = new PhysicsWorld(65536);
        }

        static void ReadDynamicsManager(string path)
        {
            if (!File.Exists(path)) return;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                int colon = line.IndexOf(':');
                if (colon < 0) continue;
                string key = line.Substring(0, colon), val = line.Substring(colon + 1).Trim();
                switch (key)
                {
                    case "m_Gravity": World.Gravity = N(ParseVec(val)); break;
                    case "m_DefaultContactOffset": DefaultContactOffset = F(val); break;
                    case "m_QueriesHitTriggers": QueriesHitTriggers = val == "1"; break;
                    case "m_QueriesHitBackfaces": QueriesHitBackfaces = val == "1"; break;
                    case "m_AutoSimulation": AutoSimulation = val != "0"; break;
                    case "m_AutoSyncTransforms": AutoSyncTransforms = val == "1"; break;
                    case "m_DefaultMaxAngularSpeed": DefaultMaxAngularSpeed = F(val); break;
                    case "m_BounceThreshold": BounceThreshold = F(val); break;
                    case "m_SleepThreshold": SleepThreshold = F(val); break;
                    case "m_LayerCollisionMatrix":
                        if (val.Length >= 32 * 8)
                        {
                            var m = new bool[32 * 32];
                            for (int row = 0; row < 32; row++)
                            {
                                uint bits = 0;
                                for (int b = 0; b < 4; b++)
                                    bits |= (uint)byte.Parse(val.Substring(row * 8 + b * 2, 2), NumberStyles.HexNumber) << (8 * b);
                                for (int col = 0; col < 32; col++) m[row * 32 + col] = (bits & (1u << col)) != 0;
                            }
                            // Unity keeps it symmetric; trust the lower of the two halves like the editor shows it
                            for (int a = 0; a < 32; a++) for (int b = 0; b < 32; b++) m[a * 32 + b] = m[a * 32 + b] && m[b * 32 + a];
                            World.SetMatrix(m);
                        }
                        break;
                }
            }
        }
        static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);
        static Vector3 ParseVec(string s)
        {
            // {x: 0, y: -9.81, z: 0}
            var v = Vector3.zero;
            foreach (var part in s.Trim('{', '}').Split(','))
            {
                var kv = part.Split(':');
                if (kv.Length != 2) continue;
                float f = F(kv[1].Trim());
                switch (kv[0].Trim()) { case "x": v.x = f; break; case "y": v.y = f; break; case "z": v.z = f; break; }
            }
            return v;
        }

        static void ReadTagManager(string path)
        {
            if (!File.Exists(path)) return;
            var lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].TrimEnd() != "  layers:") continue;
                for (int l = 0; l < 32 && i + 1 + l < lines.Length; l++)
                {
                    var s = lines[i + 1 + l];
                    if (!s.StartsWith("  - ") && s.TrimEnd() != "  -") break;
                    var name = s.Length > 4 ? s.Substring(4).Trim() : "";
                    LayerMask.Names[l] = name;
                }
                break;
            }
        }

        // ---- dirty tracking ----
        internal static void MarkDirty(Collider c)
        {
            if (c.queued) { anyDirty = true; return; }
            c.queued = true;
            dirtyColliders.Add(c);
            anyDirty = true;
        }
        internal static void MarkDirty(Rigidbody rb)
        {
            if (rb.queued) { anyDirty = true; return; }
            rb.queued = true;
            dirtyRbs.Add(rb);
            anyDirty = true;
        }
        internal static void MarkSubtreeColliders(Rigidbody rb)
        {
            foreach (var c in rb.GetComponentsInChildren<Collider>(true))
                if (c.live) MarkDirty(c);
        }

        internal static void FlushIfDirty() { if (anyDirty) Flush(); }

        static bool Alive(Rigidbody rb) => (object)rb != null && rb.live && !rb.destroyed && rb.go != null;
        static bool Alive(Collider c) => (object)c != null && c.live && !c.destroyed && c.go != null;

        /// <summary>Applies every queued registration/shape/settings change.</summary>
        public static void Flush()
        {
            if (!anyDirty) return;
            EnsureWorld();
            int guard = 0;
            while (anyDirty && guard++ < 8)
            {
                anyDirty = false;
                rbScratch.Clear(); rbScratch.AddRange(dirtyRbs); dirtyRbs.Clear();
                foreach (var rb in rbScratch) rb.queued = false;
                colScratch.Clear(); colScratch.AddRange(dirtyColliders); dirtyColliders.Clear();
                foreach (var c in colScratch) c.queued = false;
                rbBuild.Clear();

                // 1. rigidbodies that went away: their colliders become static
                foreach (var rb in rbScratch)
                {
                    if (Alive(rb)) { if (!rbBuild.Contains(rb)) rbBuild.Add(rb); continue; }
                    foreach (var p in rb.parts) { p.body = null; if (!colScratch.Contains(p)) colScratch.Add(p); }
                    rb.parts.Clear();
                    if (rb.body != null) { DestroyBody(rb.body); rb.body = null; }
                }
                // 2. colliders
                foreach (var c in colScratch) ProcessCollider(c);
                // 3. rigidbodies to (re)build
                foreach (var rb in rbBuild) if (Alive(rb)) BuildRigidbody(rb);
            }
            if (ignoresDirty) RebuildIgnores();
            World.OptimizeIfNeeded();
        }

        static void Detach(Collider c)
        {
            if (c is TerrainCollider tc) { DestroyTiles(tc); terrains.Remove(tc); }
            var rb = c.resolvedRb;
            if ((object)rb != null && rb.parts.Remove(c) && !rbBuild.Contains(rb)) rbBuild.Add(rb);
            var b = c.body;
            c.body = null;
            if (b == null) return;
            if ((object)b.rb != null) { if (!rbBuild.Contains(b.rb)) rbBuild.Add(b.rb); }
            else if ((object)b.single == c) DestroyBody(b);
        }

        static void ProcessCollider(Collider c)
        {
            Detach(c);
            c.resolvedRb = null;
            if (!Alive(c)) return;
            var rb = c.FindRigidbody();
            if ((object)rb != null && !Alive(rb)) rb = null;
            c.resolvedRb = rb;
            if (c is TerrainCollider tc)
            {
                tc.BuildTiles();
                if (!terrains.Contains(tc)) terrains.Add(tc);
                return;
            }
            c.Rebuild();
            if (c.localShape == null) return;
            if ((object)rb != null && !c.m_IsTrigger)
            {
                rb.parts.Add(c);
                if (!rbBuild.Contains(rb)) rbBuild.Add(rb);
                return;
            }
            CreateSingle(c);
        }

        static BodyDesc StaticDesc(Collider c, bool trigger) => new BodyDesc
        {
            Motion = Kettle.Physics.Motion.Static,
            Layer = Layers.Make(c.go.layerValue, trigger, false, false),
            Sensor = trigger,
            Friction = c.m_Material != null ? c.m_Material.m_DynamicFriction : 0.6f,
            Restitution = c.m_Material != null ? c.m_Material.m_Bounciness : 0f,
            GravityFactor = 1f,
        };

        static PhysBody NewBody()
        {
            var pb = new PhysBody { listIndex = bodies.Count };
            bodies.Add(pb);
            if (ignorePairs.Count > 0) ignoresDirty = true;
            return pb;
        }

        static void CreateSingle(Collider c)
        {
            var t = c.transform;
            var pb = NewBody();
            pb.single = c; pb.t = t;
            var pos = t.position; var rot = t.rotation;
            pb.id = World.CreateBody(c.localShape, N(pos), N(rot), StaticDesc(c, c.m_IsTrigger), pb, false);
            pb.simPos = pb.prevPos = pos; pb.simRot = pb.prevRot = rot;
            Record(pb);
            c.body = pb;
        }

        internal static void CreateTile(TerrainCollider tc, int tile, Shape shape)
        {
            if (shape == null) return;
            var t = tc.transform;
            var pb = NewBody();
            pb.terrain = tc; pb.tile = tile; pb.t = t;
            var pos = t.position;
            pb.id = World.CreateBody(shape, N(pos), NQuat.Identity, StaticDesc(tc, false), pb, false);
            pb.simPos = pb.prevPos = pos;
            Record(pb);
            tc.tiles.Add(pb);
            tc.body = pb;   // any tile: marks the collider as registered
        }

        internal static void ReplaceTileShape(TerrainCollider tc, int tile, Shape shape)
        {
            foreach (var pb in tc.tiles)
                if (pb.tile == tile) { World.SetShape(pb.id, shape, false, false); return; }
            CreateTile(tc, tile, shape);
        }

        internal static void DestroyTiles(TerrainCollider tc)
        {
            foreach (var pb in tc.tiles) DestroyBody(pb);
            tc.tiles.Clear();
            tc.body = null;
        }

        internal static void TerrainHeightsChanged(TerrainData data, RectInt region)
        {
            foreach (var tc in terrains)
                if ((object)tc.m_TerrainData == data) { tc.MarkRegion(region); tc.regionsReported = true; }
        }

        static void DestroyBody(PhysBody pb)
        {
            if (pb.id.IsValid) { World.DestroyBody(pb.id); pb.id = BodyID.Invalid; }
            if (pb.listIndex >= 0)
            {
                int i = pb.listIndex, last = bodies.Count - 1;
                bodies[i] = bodies[last]; bodies[i].listIndex = i; bodies.RemoveAt(last);
                pb.listIndex = -1;
            }
            if (pb.rbListIndex >= 0)
            {
                int i = pb.rbListIndex, last = rbBodies.Count - 1;
                rbBodies[i] = rbBodies[last]; rbBodies[i].rbListIndex = i; rbBodies.RemoveAt(last);
                pb.rbListIndex = -1;
            }
            if (pb.subGroup >= 0) ignoresDirty = true;
        }

        static AllowedDOFs Dofs(RigidbodyConstraints c)
        {
            var d = AllowedDOFs.All;
            if ((c & RigidbodyConstraints.FreezePositionX) != 0) d &= ~AllowedDOFs.TranslationX;
            if ((c & RigidbodyConstraints.FreezePositionY) != 0) d &= ~AllowedDOFs.TranslationY;
            if ((c & RigidbodyConstraints.FreezePositionZ) != 0) d &= ~AllowedDOFs.TranslationZ;
            if ((c & RigidbodyConstraints.FreezeRotationX) != 0) d &= ~AllowedDOFs.RotationX;
            if ((c & RigidbodyConstraints.FreezeRotationY) != 0) d &= ~AllowedDOFs.RotationY;
            if ((c & RigidbodyConstraints.FreezeRotationZ) != 0) d &= ~AllowedDOFs.RotationZ;
            if (d == 0) { Log.NotYet("RigidbodyConstraints.FreezeAll (body moves freely in rotation)"); d = AllowedDOFs.RotationX | AllowedDOFs.RotationY | AllowedDOFs.RotationZ; }
            return d;
        }

        static ObjectLayer RbLayer(Rigidbody rb) => Layers.Make(rb.go.layerValue, false, true, !rb.detectCollisionsValue || rb.parts.Count == 0);

        static void BuildRigidbody(Rigidbody rb)
        {
            var t = rb.transform;
            for (int i = rb.parts.Count - 1; i >= 0; i--)
            {
                var p = rb.parts[i];
                if (!Alive(p) || (object)p.resolvedRb != rb || p.localShape == null) { rb.parts.RemoveAt(i); if (p.body != null && (object)p.body.rb == rb) p.body = null; }
            }
            var pb = rb.body;
            var tPos = t.position; var tRot = t.rotation;
            Vector3 pos = tPos, v = rb.pendingVelocity, w = rb.pendingAngular;
            Quaternion rot = tRot;
            bool fresh = pb == null;
            if (!fresh)
            {
                if (pb.id.IsValid)
                {
                    var id = pb.id;
                    v = U(World.Bodies.GetLinearVelocity(ref id));
                    w = U(World.Bodies.GetAngularVelocity(ref id));
                    if (t.version == pb.version) { pos = pb.simPos; rot = pb.simRot; }
                    World.DestroyBody(pb.id);
                    pb.id = BodyID.Invalid;
                }
            }
            else
            {
                pb = NewBody();
                pb.rb = rb; pb.t = t;
                pb.rbListIndex = rbBodies.Count; rbBodies.Add(pb);
                rb.body = pb;
            }
            rb.pendingVelocity = rb.pendingAngular = Vector3.zero;

            // parts → one shape in the rigidbody's space
            var invRot = Quaternion.Inverse(tRot);
            partScratch.Clear();
            bool identityOnly = rb.parts.Count == 1;
            foreach (var p in rb.parts)
            {
                var pt = p.transform;
                p.relPos = invRot * (pt.position - tPos);
                p.relRot = (invRot * pt.rotation).normalized;
                p.partVersion = pt.version;
                if ((object)pt != t) identityOnly = false;
                partScratch.Add((p.localShape, N(p.relPos), N(p.relRot)));
            }
            Shape shape;
            if (rb.parts.Count == 0) shape = Shapes.Sphere(0.05f);
            else if (identityOnly) shape = rb.parts[0].localShape;
            else if (rb.parts.Count == 1) shape = Shapes.Place(rb.parts[0].localShape, partScratch[0].Item2, partScratch[0].Item3);
            else shape = Shapes.MutableCompound(partScratch);
            pb.bits = rb.parts.Count > 1 ? Shapes.CompoundBits(rb.parts.Count) : 0;

            var mat = rb.parts.Count > 0 ? rb.parts[0].m_Material : null;
            var desc = new BodyDesc
            {
                Motion = rb.m_IsKinematic ? Kettle.Physics.Motion.Kinematic : Kettle.Physics.Motion.Dynamic,
                Layer = RbLayer(rb),
                AllowMotionChange = true,
                Mass = rb.m_Mass,
                Friction = mat != null ? mat.m_DynamicFriction : 0.6f,
                Restitution = mat != null ? mat.m_Bounciness : 0f,
                LinearDamping = rb.m_LinearDamping,
                AngularDamping = rb.m_AngularDamping,
                GravityFactor = rb.m_UseGravity ? 1f : 0f,
                MaxAngularVelocity = rb.maxAngularVelocityValue,
                ContinuousCollision = rb.m_CollisionDetection == CollisionDetectionMode.Continuous || rb.m_CollisionDetection == CollisionDetectionMode.ContinuousDynamic,
                Dofs = Dofs(rb.m_Constraints),
            };
            pb.id = World.CreateBody(shape, N(pos), N(rot.normalized), desc, pb, true);
            if (!rb.m_IsKinematic && (v != Vector3.zero || w != Vector3.zero))
            {
                var id = pb.id; var nv = N(v); var nw = N(w);
                World.Bodies.SetLinearAndAngularVelocity(ref id, ref nv, ref nw);
            }
            pb.simPos = pos; pb.simRot = rot;
            if (fresh) { pb.prevPos = pos; pb.prevRot = rot; }
            foreach (var p in rb.parts) p.body = pb;
            Record(pb);
        }

        /// <summary>Remembers the transform's pose as synced.</summary>
        static void Record(PhysBody pb)
        {
            var t = pb.t;
            pb.version = t.version;
            pb.lastPos = t.position;
            pb.lastRot = t.rotation;
        }

        internal static void ApplyMotionType(Rigidbody rb)
        {
            var id = rb.body.id;
            var bi = World.Bodies;
            if (rb.m_IsKinematic)
            {
                var z = NVec3.Zero;
                bi.SetLinearAndAngularVelocity(ref id, ref z, ref z);
            }
            bi.SetMotionType(ref id, rb.m_IsKinematic ? MotionType.Kinematic : MotionType.Dynamic, Activation.Activate);
        }
        internal static void ApplyLayer(Rigidbody rb)
        {
            var id = rb.body.id; var l = RbLayer(rb);
            World.Bodies.SetObjectLayer(ref id, ref l);
        }
        internal static void ApplyMotionQuality(Rigidbody rb)
        {
            var id = rb.body.id;
            bool ccd = rb.m_CollisionDetection == CollisionDetectionMode.Continuous || rb.m_CollisionDetection == CollisionDetectionMode.ContinuousDynamic;
            World.Bodies.SetMotionQuality(ref id, ccd ? MotionQuality.LinearCast : MotionQuality.Discrete);
        }

        /// <summary>Moves a body to a pose right away (rb.position / rb.rotation, transform sync).</summary>
        internal static void Teleport(PhysBody pb, Vector3 pos, Quaternion rot, bool posChanged, bool rotChanged)
        {
            if (!pb.id.IsValid) return;
            var id = pb.id;
            var np = N(pos); var nr = N(rot);
            bool wake = (object)pb.rb != null && !pb.rb.m_IsKinematic;
            World.Bodies.SetPositionAndRotation(ref id, ref np, ref nr, wake ? Activation.Activate : Activation.DontActivate);
            pb.simPos = pos; pb.simRot = rot;
        }

        // ---- transform sync ----
        /// <summary>Pushes moved transforms into the physics world (Physics.SyncTransforms).</summary>
        public static void SyncTransforms()
        {
            Flush();
            for (int i = 0; i < bodies.Count; i++) SyncBody(bodies[i]);
            if (anyDirty) Flush();
        }

        static bool Near(Vector3 a, Vector3 b) => (a - b).sqrMagnitude < 1e-10f;
        static bool Near(Quaternion a, Quaternion b) => Mathf.Abs(Quaternion.Dot(a, b)) > 1f - 1e-7f;

        static void SyncBody(PhysBody pb)
        {
            var t = pb.t;
            if ((object)t == null || t.destroyed) return;
            var rb = pb.rb;
            if ((object)rb != null)
            {
                var parts = rb.parts;
                for (int i = 0; i < parts.Count; i++)
                {
                    var p = parts[i];
                    var pt = p.transform;
                    int v = pt.version;
                    if (v == p.partVersion) continue;
                    p.partVersion = v;
                    if (!pt.lossyScale.Equals(p.bakedScale)) { MarkDirty(p); continue; }
                    if ((object)pt != t)
                    {
                        var inv = Quaternion.Inverse(t.rotation);
                        var rp = inv * (pt.position - t.position);
                        var rr = inv * pt.rotation;
                        if (!Near(rp, p.relPos) || !Near(rr, p.relRot)) MarkDirty(rb);
                    }
                }
            }
            if (t.version == pb.version) return;
            pb.version = t.version;
            var single = pb.single;
            if ((object)single != null)
            {
                if (!t.lossyScale.Equals(single.bakedScale)) { MarkDirty(single); return; }
                if ((object)single.FindRigidbody() != single.resolvedRb) { MarkDirty(single); return; }
            }
            var pos = t.position;
            var rot = (object)pb.terrain != null ? Quaternion.identity : t.rotation;
            bool pc = !pos.Equals(pb.lastPos), rc = !rot.Equals(pb.lastRot);
            if (!pc && !rc) return;
            pb.lastPos = pos; pb.lastRot = rot;
            Teleport(pb, pc ? pos : pb.simPos, rc ? rot : pb.simRot, pc, rc);
        }

        /// <summary>Writes a world pose to a transform with one hierarchy invalidation.</summary>
        static void SetWorldPose(Transform t, Vector3 p, Quaternion r)
        {
            var parent = t.parentRef;
            if ((object)parent == null) { t.localPos = p; t.localRot = r; }
            else
            {
                t.localPos = parent.InverseTransformPoint(p);
                t.localRot = (Quaternion.Inverse(parent.rotation) * r).normalized;
            }
            t.MarkDirty();
        }

        static void WriteTransform(PhysBody pb, Vector3 p, Quaternion r)
        {
            SetWorldPose(pb.t, p, r);
            Record(pb);
            var parts = pb.rb.parts;
            for (int i = 0; i < parts.Count; i++) parts[i].partVersion = parts[i].transform.version;
        }

        // ---- the loop ----
        static void BeforeFixedUpdate()
        {
            for (int i = 0; i < rbBodies.Count; i++)
            {
                var pb = rbBodies[i];
                pb.prevPos = pb.simPos; pb.prevRot = pb.simRot;
                if (pb.interpolatedWrite)
                {
                    pb.interpolatedWrite = false;
                    // like Unity: during FixedUpdate an interpolated body's transform shows the simulated pose
                    if (pb.t.version == pb.version) WriteTransform(pb, pb.simPos, pb.simRot);
                }
            }
        }

        static void PhysicsStep()
        {
            if (Mode != SimulationMode.FixedUpdate || !AutoSimulation) return;
            Simulate(Time.fixedDeltaTime);
        }

        /// <summary>One simulation step: queued changes, transform sync, kinematic moves, Jolt, write-back.</summary>
        public static void Simulate(float dt)
        {
            EnsureWorld();
            Flush();
            for (int i = 0; i < terrains.Count; i++) terrains[i].Poll();
            for (int i = 0; i < bodies.Count; i++) SyncBody(bodies[i]);
            if (anyDirty) Flush();

            var bi = World.Bodies;
            for (int i = 0; i < rbBodies.Count; i++)
            {
                var pb = rbBodies[i];
                var rb = pb.rb;
                if (!rb.hasMoveTarget || !pb.id.IsValid) continue;
                var tp = rb.movePosSet ? rb.movePos : pb.simPos;
                var tr = rb.moveRotSet ? rb.moveRot : pb.simRot;
                rb.hasMoveTarget = rb.movePosSet = rb.moveRotSet = false;
                if (!rb.m_IsKinematic) continue;
                var id = pb.id; var np = N(tp); var nr = N(tr);
                bi.MoveKinematic(ref id, ref np, ref nr, dt);
                pb.movedKinematic = true;
            }

            if (dt > 0) World.Step(dt);

            for (int i = 0; i < rbBodies.Count; i++)
            {
                var pb = rbBodies[i];
                if (!pb.id.IsValid) continue;
                var rb = pb.rb;
                if (rb.m_IsKinematic && !pb.movedKinematic) continue;
                var id = pb.id;
                bi.GetPosition(ref id, out var np);
                var nr = bi.GetRotation(ref id);
                if (pb.movedKinematic)
                {
                    pb.movedKinematic = false;
                    var z = NVec3.Zero;
                    bi.SetLinearAndAngularVelocity(ref id, ref z, ref z);
                }
                var p = U(np); var r = U(nr);
                if (p.Equals(pb.simPos) && r.Equals(pb.simRot) && pb.t.version == pb.version && p.Equals(pb.lastPos) && r.Equals(pb.lastRot)) continue;
                pb.simPos = p; pb.simRot = r;
                WriteTransform(pb, p, r);
            }
        }

        static void Interpolate()
        {
            float fdt = Time.fixedDeltaTime;
            float alpha = fdt > 0 ? Mathf.Clamp01((float)((Time.timeD - Time.fixedTimeD) / fdt)) : 1f;
            for (int i = 0; i < rbBodies.Count; i++)
            {
                var pb = rbBodies[i];
                var rb = pb.rb;
                if (rb.m_Interpolate == RigidbodyInterpolation.None || !pb.id.IsValid) continue;
                if (pb.t.version != pb.version) continue;      // moved by a script since: leave it
                if (pb.prevPos.Equals(pb.simPos) && pb.prevRot.Equals(pb.simRot)) continue;
                var p = Vector3.LerpUnclamped(pb.prevPos, pb.simPos, alpha);
                var r = Quaternion.SlerpUnclamped(pb.prevRot, pb.simRot, alpha);
                WriteTransform(pb, p, r);
                pb.interpolatedWrite = true;
            }
        }

        // ---- IgnoreCollision (body pairs, through Jolt collision groups) ----
        internal static readonly HashSet<(Collider, Collider)> ignorePairs = new HashSet<(Collider, Collider)>();
        static bool ignoresDirty;
        static GroupFilterTable groupTable;
        static readonly List<PhysBody> grouped = new List<PhysBody>();
        const int MaxSubGroups = 256;

        static (Collider, Collider) Key(Collider a, Collider b) => a.GetInstanceID() < b.GetInstanceID() ? (a, b) : (b, a);

        internal static void SetIgnore(Collider a, Collider b, bool ignore)
        {
            if ((object)a == null || (object)b == null || (object)a == b) return;
            var k = Key(a, b);
            bool changed = ignore ? ignorePairs.Add(k) : ignorePairs.Remove(k);
            if (changed) { ignoresDirty = true; anyDirty = true; }
        }
        internal static bool GetIgnore(Collider a, Collider b) => (object)a != null && (object)b != null && ignorePairs.Contains(Key(a, b));

        /// <summary>Unity drops a collider's IgnoreCollision pairs when it is disabled.</summary>
        internal static void ForgetIgnores(Collider c)
        {
            if (ignorePairs.Count == 0) return;
            if (ignorePairs.RemoveWhere(p => (object)p.Item1 == c || (object)p.Item2 == c) > 0) ignoresDirty = true;
        }

        static void RebuildIgnores()
        {
            ignoresDirty = false;
            var bi = World.Bodies;
            var none = new CollisionGroup();
            foreach (var pb in grouped)
            {
                if (pb.id.IsValid && pb.subGroup >= 0) { var id = pb.id; bi.SetCollisionGroup(ref id, ref none); }
                pb.subGroup = -1;
            }
            grouped.Clear();
            if (ignorePairs.Count == 0) return;
            groupTable = new GroupFilterTable(MaxSubGroups);
            foreach (var (a, b) in ignorePairs)
            {
                var ba = a.body; var bb = b.body;
                if (ba == null || bb == null || ba == bb || !ba.id.IsValid || !bb.id.IsValid) continue;
                if (ba.subGroup < 0) { if (grouped.Count >= MaxSubGroups) { Log.NotYet("IgnoreCollision: more than 256 bodies"); continue; } ba.subGroup = grouped.Count; grouped.Add(ba); }
                if (bb.subGroup < 0) { if (grouped.Count >= MaxSubGroups) { Log.NotYet("IgnoreCollision: more than 256 bodies"); continue; } bb.subGroup = grouped.Count; grouped.Add(bb); }
                groupTable.DisableCollision(new CollisionSubGroupID((uint)ba.subGroup), new CollisionSubGroupID((uint)bb.subGroup));
            }
            foreach (var pb in grouped)
            {
                var g = new CollisionGroup(groupTable, new CollisionGroupID(0), new CollisionSubGroupID((uint)pb.subGroup));
                var id = pb.id;
                bi.SetCollisionGroup(ref id, ref g);
            }
        }

        // ---- helpers for queries ----
        internal static Vector3 ClosestPointGeneric(Collider c, Vector3 position)
        {
            var b = c.bounds;
            float sep = Mathf.Sqrt(b.SqrDistance(position)) + 0.1f;
            int n = UnityEngine.Physics.CollideWith(c, QueryShapes.Sphere(1e-4f), NVec3.One, position, Quaternion.identity, sep);
            if (n == 0) return b.ClosestPoint(position);
            ref var h = ref World.Hits[0];
            return h.Depth > 0f ? position : U(h.Point);
        }

        /// <summary>Drops everything (tests, scene resets).</summary>
        public static void Reset()
        {
            foreach (var pb in bodies.ToArray()) DestroyBody(pb);
            bodies.Clear(); rbBodies.Clear(); terrains.Clear();
            dirtyColliders.Clear(); dirtyRbs.Clear(); ignorePairs.Clear(); grouped.Clear();
            anyDirty = false;
        }
    }
}
