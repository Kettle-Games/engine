using System;
using System.Numerics;
using JoltPhysicsSharp;

namespace Kettle.Physics
{
    /// <summary>
    /// Jolt object layers: 32 game layers × trigger × moving × no-collide. Broadphase layer 0 holds static
    /// bodies, 1 moving ones (kinematic or dynamic).
    /// </summary>
    public static class Layers
    {
        public const int Trigger = 32, Moving = 64, NoCollide = 128, Count = 256;
        public static ObjectLayer Make(int gameLayer, bool trigger, bool moving, bool noCollide)
            => new ObjectLayer((uint)((gameLayer & 31) | (trigger ? Trigger : 0) | (moving ? Moving : 0) | (noCollide ? NoCollide : 0)));
        public static int GameLayer(uint objectLayer) => (int)(objectLayer & 31);
        public static bool IsTrigger(uint objectLayer) => (objectLayer & Trigger) != 0;
        public static bool IsMoving(uint objectLayer) => (objectLayer & Moving) != 0;
        public static bool IsNoCollide(uint objectLayer) => (objectLayer & NoCollide) != 0;
    }

    public enum Motion { Static, Kinematic, Dynamic }

    /// <summary>Everything a body is created with besides its shape and pose.</summary>
    public struct BodyDesc
    {
        public Motion Motion;
        public ObjectLayer Layer;
        public bool Sensor;
        public bool AllowMotionChange;     // rigidbodies: can switch between kinematic and dynamic
        public float Mass;                 // >0: override the mass (inertia from the shape)
        public float Friction, Restitution;
        public float LinearDamping, AngularDamping;
        public float GravityFactor;
        public float MaxAngularVelocity;
        public bool ContinuousCollision;
        public AllowedDOFs Dofs;
    }

    /// <summary>
    /// One Jolt PhysicsSystem with 32 layers and a collision matrix. Bodies are created and removed here so every
    /// body index maps back to an owner object (the physics system's per-body record) and its shape, which queries
    /// need to turn raw hits into colliders and normals without allocating.
    /// Main thread only (queries use the no-lock interfaces and must not run during Step).
    /// </summary>
    public sealed partial class PhysicsWorld : IDisposable
    {
        static bool foundationReady;

        /// <summary>Starts Jolt once per process. False when its native code isn't here: on iOS and the browser joltc is
        /// linked into the app itself, so the call is the only way to find out.</summary>
        internal static bool InitFoundation()
        {
            if (foundationReady) return true;
            try { foundationReady = Foundation.Init(false); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            return foundationReady;
        }

        public readonly JoltPhysicsSharp.PhysicsSystem System;
        readonly BroadPhaseLayerInterfaceTable broadPhaseLayers;
        readonly ObjectLayerPairFilterTable pairFilter;
        readonly ObjectVsBroadPhaseLayerFilterTable objectVsBroadPhase;
        readonly JobSystem jobs;
        readonly TempAllocator temp;
        readonly bool[] matrix = new bool[32 * 32];

        // body index → owner / shape (Jolt body indices are dense, < MaxBodies)
        object[] owners;
        Shape[] shapes;
        public readonly int MaxBodies;
        public int BodyCount { get; private set; }
        int addedSinceOptimize;

        public BodyInterface Bodies => System.BodyInterfaceNoLock;

        public PhysicsWorld(int maxBodies = 65536)
        {
            if (!InitFoundation()) throw new InvalidOperationException("Jolt Foundation.Init failed");
            MaxBodies = maxBodies;
            owners = new object[maxBodies];
            Alive.Made();
            shapes = new Shape[maxBodies];

            broadPhaseLayers = new BroadPhaseLayerInterfaceTable(Layers.Count, 2);
            for (uint l = 0; l < Layers.Count; l++)
                broadPhaseLayers.MapObjectToBroadPhaseLayer(new ObjectLayer(l), new BroadPhaseLayer((byte)(Layers.IsMoving(l) ? 1 : 0)));
            pairFilter = new ObjectLayerPairFilterTable(Layers.Count);
            for (int i = 0; i < matrix.Length; i++) matrix[i] = true;
            // Everything that could ever collide is enabled before the broadphase filter table is derived
            // from it, so later matrix changes only narrow things down.
            ApplyPairs(all: true);
            objectVsBroadPhase = new ObjectVsBroadPhaseLayerFilterTable(broadPhaseLayers, 2, pairFilter, Layers.Count);

            var settings = new PhysicsSystemSettings
            {
                MaxBodies = maxBodies,
                NumBodyMutexes = 0,
                MaxBodyPairs = 65536,
                MaxContactConstraints = 16384,
                ObjectLayerPairFilter = pairFilter,
                BroadPhaseLayerInterface = broadPhaseLayers,
                ObjectVsBroadPhaseLayerFilter = objectVsBroadPhase,
            };
            System = new JoltPhysicsSharp.PhysicsSystem(settings);
            var ps = System.Settings;
            ps.PenetrationSlop = 0.005f;            // bodies settle this far into what they rest on
            ps.SpeculativeContactDistance = 0.01f;
            System.Settings = ps;
            System.Gravity = new Vector3(0, -9.81f, 0);

            // the browser has no threads for Jolt (.NET 10's are experimental): 0 runs its jobs on the calling thread
            int threads = OperatingSystem.IsBrowser() ? 0 : Math.Clamp(Environment.ProcessorCount - 1, 1, 4);
            var cfg = new JobSystemThreadPoolConfig { maxJobs = 1024, maxBarriers = 8, numThreads = threads };
            jobs = new JobSystemThreadPool(in cfg);
            temp = TempAllocator.CreateImplWithMallocFallback(16 * 1024 * 1024);
        }

        public Vector3 Gravity { get => System.Gravity; set { if (Sane.Fine(value)) System.Gravity = value; } }

        // ---- layer collision matrix ----
        public bool GetLayerCollision(int a, int b) => matrix[(a & 31) * 32 + (b & 31)];
        public void SetLayerCollision(int a, int b, bool collide)
        {
            a &= 31; b &= 31;
            if (matrix[a * 32 + b] == collide) return;
            matrix[a * 32 + b] = matrix[b * 32 + a] = collide;
            for (int va = 0; va < 8; va++)
                for (int vb = 0; vb < 8; vb++)
                {
                    uint la = (uint)(a | (va << 5)), lb = (uint)(b | (vb << 5));
                    SetPair(la, lb, Collides(la, lb, false));
                }
        }
        public void SetMatrix(bool[] m32x32)
        {
            Array.Copy(m32x32, matrix, 32 * 32);
            ApplyPairs(all: false);
        }

        bool Collides(uint a, uint b, bool all)
        {
            if (Layers.IsNoCollide(a) || Layers.IsNoCollide(b)) return false;
            if (Layers.IsTrigger(a) || Layers.IsTrigger(b)) return false;   // triggers are query-only (no callbacks yet)
            if (!Layers.IsMoving(a) && !Layers.IsMoving(b)) return false;
            return all || matrix[Layers.GameLayer(a) * 32 + Layers.GameLayer(b)];
        }
        void SetPair(uint a, uint b, bool on)
        {
            if (on) pairFilter.EnableCollision(new ObjectLayer(a), new ObjectLayer(b));
            else pairFilter.DisableCollision(new ObjectLayer(a), new ObjectLayer(b));
        }
        void ApplyPairs(bool all)
        {
            for (uint a = 0; a < Layers.Count; a++)
                for (uint b = a; b < Layers.Count; b++)
                    SetPair(a, b, Collides(a, b, all));
        }

        // ---- bodies ----
        /// <summary>A body of that shape, pose and mass, or an invalid ID when the world has no room for more.</summary>
        public BodyID CreateBody(Shape shape, Vector3 position, Quaternion rotation, in BodyDesc d, object owner, bool activate = true)
        {
            var motion = d.Motion == Motion.Static ? MotionType.Static : d.Motion == Motion.Kinematic ? MotionType.Kinematic : MotionType.Dynamic;
            using var bcs = new BodyCreationSettings(shape, in position, in rotation, motion, d.Layer);
            bcs.IsSensor = d.Sensor;
            bcs.Friction = d.Friction;
            bcs.Restitution = d.Restitution;
            if (d.Motion != Motion.Static || d.AllowMotionChange)
            {
                bcs.AllowDynamicOrKinematic = d.AllowMotionChange;
                bcs.LinearDamping = d.LinearDamping;
                bcs.AngularDamping = d.AngularDamping;
                bcs.GravityFactor = d.GravityFactor;
                if (d.MaxAngularVelocity > 0) bcs.MaxAngularVelocity = d.MaxAngularVelocity;
                bcs.MotionQuality = d.ContinuousCollision ? MotionQuality.LinearCast : MotionQuality.Discrete;
                bcs.AllowedDOFs = d.Dofs == 0 ? AllowedDOFs.All : d.Dofs;
                bcs.EnhancedInternalEdgeRemoval = true;   // smooth sliding over mesh/heightfield internal edges and terrain tile seams
                bcs.CollideKinematicVsNonDynamic = false;
                if (d.Mass > 0)
                {
                    bcs.OverrideMassProperties = OverrideMassProperties.CalculateInertia;
                    var mp = new MassProperties { Mass = d.Mass };
                    if (d.Motion == Motion.Dynamic && !HasMass(shape))
                    {
                        // a flat hull weighs nothing: scaling its inertia to the mass makes NaN, so it turns as a small box does
                        mp.SetMassAndInertiaOfSolidBox(new Vector3(0.1f), 1000);
                        mp.ScaleToMass(d.Mass);
                        bcs.OverrideMassProperties = OverrideMassProperties.MassAndInertiaProvided;
                    }
                    bcs.MassPropertiesOverride = mp;
                }
            }
            var id = Bodies.CreateAndAddBody(bcs, activate && d.Motion != Motion.Static ? Activation.Activate : Activation.DontActivate);
            if (id.IsInvalid) return id;
            owners[id.Index] = owner;
            shapes[id.Index] = shape;
            BodyCount++;
            addedSinceOptimize++;
            return id;
        }

        static bool HasMass(Shape shape)
        {
            shape.GetMassProperties(out var m);
            return m.Mass > 0 && float.IsFinite(m.Mass) && Turns(m.Inertia.M11) && Turns(m.Inertia.M22) && Turns(m.Inertia.M33);
            static bool Turns(float i) => i > 0 && float.IsFinite(i);
        }

        public void DestroyBody(BodyID id)
        {
            if (id.IsInvalid) return;
            var bi = Bodies;
            bi.RemoveAndDestroyBody(in id);
            owners[id.Index] = null;
            shapes[id.Index] = null;
            BodyCount--;
        }

        /// <summary>Replaces a body's shape (the old wrapper is not disposed here).</summary>
        public void SetShape(BodyID id, Shape shape, bool updateMass, bool activate)
        {
            var bi = Bodies;
            bi.SetShape(in id, in shape, updateMass, activate ? Activation.Activate : Activation.DontActivate);
            shapes[id.Index] = shape;
        }

        public object OwnerOf(BodyID id) => id.IsInvalid ? null : owners[id.Index];
        public Shape ShapeOf(BodyID id) => id.IsInvalid ? null : shapes[id.Index];

        /// <summary>After adding many bodies at once (a scene load), rebuild the broadphase tree for fast queries.</summary>
        public void OptimizeIfNeeded(int threshold = 64)
        {
            if (addedSinceOptimize < threshold) return;
            System.OptimizeBroadPhase();
            addedSinceOptimize = 0;
        }

        public PhysicsUpdateError Step(float dt, int collisionSteps = 1)
        {
            if (addedSinceOptimize >= 64) OptimizeIfNeeded();
            return System.Update(dt, collisionSteps, temp, jobs);
        }

        static readonly Kettle.Platform.Leaks.Kind Alive = Kettle.Platform.Leaks.Of("physics world");
        bool disposed;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            ForgetHits();
            System.Dispose();
            jobs.Dispose();
            temp.Dispose();
            layerFilter.Dispose();
            Alive.Freed();
        }
    }
}
