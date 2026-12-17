using System;
using System.Collections.Generic;
using JoltPhysicsSharp;
using Kettle.Compat;
using Kettle.Physics;

namespace UnityEngine
{
    /// <summary>
    /// A Jolt body made of every non-trigger collider on this GameObject and below it (down to the next
    /// Rigidbody). Settings use Unity's YAML field names. Pose reads/writes go to the body; the transform
    /// follows after each simulation step (interpolated per frame when interpolation is on).
    /// </summary>
    public partial class Rigidbody : Component
    {
        [SerializeField] internal float m_Mass = 1f;
        [SerializeField] internal float m_LinearDamping;
        [SerializeField] internal float m_AngularDamping = 0.05f;
        [SerializeField] internal Vector3 m_CenterOfMass;
        [SerializeField] internal Vector3 m_InertiaTensor = Vector3.one;
        [SerializeField] internal Quaternion m_InertiaRotation = Quaternion.identity;
        [SerializeField] internal LayerMask m_IncludeLayers;
        [SerializeField] internal LayerMask m_ExcludeLayers;
        [SerializeField] internal bool m_ImplicitCom = true;
        [SerializeField] internal bool m_ImplicitTensor = true;
        [SerializeField] internal bool m_UseGravity = true;
        [SerializeField] internal bool m_IsKinematic;
        [SerializeField] internal RigidbodyInterpolation m_Interpolate;
        [SerializeField] internal RigidbodyConstraints m_Constraints;
        [SerializeField] internal CollisionDetectionMode m_CollisionDetection;
        internal bool detectCollisionsValue = true;
        internal float maxAngularVelocityValue = 50f;   // DynamicsManager m_DefaultMaxAngularSpeed
        internal float maxLinearVelocityValue = 1e16f;
        internal float sleepThresholdValue = 0.005f;
        internal int solverIterationsValue = 6, solverVelocityIterationsValue = 1;

        // ---- runtime ----
        internal PhysBody body;
        internal readonly List<Collider> parts = new List<Collider>();
        internal bool queued;
        internal bool hasMoveTarget, moveRotSet, movePosSet;
        internal Vector3 movePos; internal Quaternion moveRot;
        internal Vector3 pendingVelocity, pendingAngular;   // set before the body exists

        internal override void OnEngineEnable() { PhysicsSystems.MarkDirty(this); PhysicsSystems.MarkSubtreeColliders(this); }
        internal override void OnEngineDisable() => PhysicsSystems.MarkDirty(this);
        internal override void OnEngineDestroy() => PhysicsSystems.MarkDirty(this);
        internal override void CopyTo(Component target, Cloner.Map map)
        {
            Cloner.CopySerialized(this, target, map);
            var t = (Rigidbody)target;
            t.detectCollisionsValue = detectCollisionsValue; t.maxAngularVelocityValue = maxAngularVelocityValue;
            t.maxLinearVelocityValue = maxLinearVelocityValue;
        }

        bool HasBody { get { if (queued) PhysicsSystems.Flush(); return (object)body != null && body.id.IsValid; } }
        internal void Rebuild() { if (live) PhysicsSystems.MarkDirty(this); }

        // ---- settings ----
        public float mass { get => m_Mass; set { value = Mathf.Max(1e-7f, value); if (m_Mass == value) return; m_Mass = value; Rebuild(); } }
        public float linearDamping { get => m_LinearDamping; set { if (m_LinearDamping == value) return; m_LinearDamping = value; Rebuild(); } }
        public float angularDamping { get => m_AngularDamping; set { if (m_AngularDamping == value) return; m_AngularDamping = value; Rebuild(); } }
        [Obsolete] public float drag { get => linearDamping; set => linearDamping = value; }
        [Obsolete] public float angularDrag { get => angularDamping; set => angularDamping = value; }
        public bool useGravity
        {
            get => m_UseGravity;
            set { if (m_UseGravity == value) return; m_UseGravity = value; if (HasBody) { var id = body.id; PhysicsSystems.World.Bodies.SetGravityFactor(ref id, value ? 1f : 0f); } }
        }
        public bool isKinematic
        {
            get => m_IsKinematic;
            set
            {
                if (m_IsKinematic == value) return;
                m_IsKinematic = value;
                hasMoveTarget = movePosSet = moveRotSet = false;
                if (HasBody) PhysicsSystems.ApplyMotionType(this);
            }
        }
        public bool detectCollisions
        {
            get => detectCollisionsValue;
            set { if (detectCollisionsValue == value) return; detectCollisionsValue = value; if (HasBody) PhysicsSystems.ApplyLayer(this); }
        }
        public RigidbodyInterpolation interpolation { get => m_Interpolate; set { if (value == RigidbodyInterpolation.Extrapolate) Kettle.Log.NotYet("RigidbodyInterpolation.Extrapolate (interpolates)"); m_Interpolate = value; } }
        public CollisionDetectionMode collisionDetectionMode { get => m_CollisionDetection; set { if (m_CollisionDetection == value) return; m_CollisionDetection = value; if (HasBody) PhysicsSystems.ApplyMotionQuality(this); } }
        public RigidbodyConstraints constraints { get => m_Constraints; set { if (m_Constraints == value) return; m_Constraints = value; Rebuild(); } }
        public bool freezeRotation
        {
            get => (m_Constraints & RigidbodyConstraints.FreezeRotation) == RigidbodyConstraints.FreezeRotation;
            set => constraints = value ? m_Constraints | RigidbodyConstraints.FreezeRotation : m_Constraints & ~RigidbodyConstraints.FreezeRotation;
        }
        public float maxAngularVelocity { get => maxAngularVelocityValue; set { maxAngularVelocityValue = value; Rebuild(); } }
        public float maxLinearVelocity { get => maxLinearVelocityValue; set { maxLinearVelocityValue = value; Kettle.Log.NotYet("Rigidbody.maxLinearVelocity"); } }
        public float maxDepenetrationVelocity { get; set; } = 1e32f;
        public float sleepThreshold { get => sleepThresholdValue; set { sleepThresholdValue = value; Kettle.Log.NotYet("Rigidbody.sleepThreshold"); } }
        public int solverIterations { get => solverIterationsValue; set => solverIterationsValue = value; }
        public int solverVelocityIterations { get => solverVelocityIterationsValue; set => solverVelocityIterationsValue = value; }
        public LayerMask includeLayers { get => m_IncludeLayers; set => m_IncludeLayers = value; }
        public LayerMask excludeLayers { get => m_ExcludeLayers; set { m_ExcludeLayers = value; if (value != 0) Kettle.Log.NotYet("Rigidbody.excludeLayers"); } }
        public Vector3 centerOfMass
        {
            get => m_CenterOfMass;
            set { m_CenterOfMass = value; m_ImplicitCom = false; Kettle.Log.NotYet("Rigidbody.centerOfMass (set)"); }
        }
        public Vector3 worldCenterOfMass
        {
            get
            {
                if (!HasBody) return transform.position;
                var id = body.id;
                return PhysicsSystems.U(PhysicsSystems.World.Bodies.GetCenterOfMassPosition(ref id));
            }
        }
        public Vector3 inertiaTensor { get => m_InertiaTensor; set { m_InertiaTensor = value; m_ImplicitTensor = false; Kettle.Log.NotYet("Rigidbody.inertiaTensor (set)"); } }
        public Quaternion inertiaTensorRotation { get => m_InertiaRotation; set => m_InertiaRotation = value; }
        public bool automaticCenterOfMass { get => m_ImplicitCom; set => m_ImplicitCom = value; }
        public bool automaticInertiaTensor { get => m_ImplicitTensor; set => m_ImplicitTensor = value; }
        public void ResetCenterOfMass() => m_ImplicitCom = true;
        public void ResetInertiaTensor() => m_ImplicitTensor = true;

        // ---- pose ----
        public Vector3 position
        {
            get => HasBody ? body.simPos : transform.position;
            set
            {
                if (!HasBody) { transform.position = value; return; }
                PhysicsSystems.Teleport(body, value, body.simRot, true, false);
            }
        }
        public Quaternion rotation
        {
            get => HasBody ? body.simRot : transform.rotation;
            set
            {
                value = value.normalized;
                if (!HasBody) { transform.rotation = value; return; }
                PhysicsSystems.Teleport(body, body.simPos, value, false, true);
            }
        }

        /// <summary>Kinematic: moves there during the next step (pushing what's in the way). Dynamic: like setting position.</summary>
        public void MovePosition(Vector3 position)
        {
            if (m_IsKinematic) { movePos = position; movePosSet = true; hasMoveTarget = true; }
            else this.position = position;
        }
        public void MoveRotation(Quaternion rot)
        {
            rot = rot.normalized;
            if (m_IsKinematic) { moveRot = rot; moveRotSet = true; hasMoveTarget = true; }
            else rotation = rot;
        }
        public void Move(Vector3 position, Quaternion rotation) { MovePosition(position); MoveRotation(rotation); }

        // ---- velocity ----
        public Vector3 linearVelocity
        {
            get
            {
                if (!HasBody) return pendingVelocity;
                var id = body.id;
                return PhysicsSystems.U(PhysicsSystems.World.Bodies.GetLinearVelocity(ref id));
            }
            set
            {
                if (!HasBody) { pendingVelocity = value; return; }
                if (m_IsKinematic) return;   // Unity ignores velocity on kinematic bodies
                var id = body.id; var v = PhysicsSystems.N(value);
                PhysicsSystems.World.Bodies.SetLinearVelocity(ref id, ref v);
            }
        }
        [Obsolete] public Vector3 velocity { get => linearVelocity; set => linearVelocity = value; }
        public Vector3 angularVelocity
        {
            get
            {
                if (!HasBody) return pendingAngular;
                var id = body.id;
                return PhysicsSystems.U(PhysicsSystems.World.Bodies.GetAngularVelocity(ref id));
            }
            set
            {
                if (!HasBody) { pendingAngular = value; return; }
                if (m_IsKinematic) return;
                var id = body.id; var v = PhysicsSystems.N(value);
                PhysicsSystems.World.Bodies.SetAngularVelocity(ref id, ref v);
            }
        }
        public Vector3 GetPointVelocity(Vector3 worldPoint)
        {
            if (!HasBody) return Vector3.zero;
            var id = body.id; var p = PhysicsSystems.N(worldPoint);
            return PhysicsSystems.U(PhysicsSystems.World.Bodies.GetPointVelocity(ref id, ref p));
        }
        public Vector3 GetRelativePointVelocity(Vector3 relativePoint) => GetPointVelocity(transform.TransformPoint(relativePoint));

        // ---- forces ----
        public void AddForce(Vector3 force) => AddForce(force, ForceMode.Force);
        public void AddForce(float x, float y, float z) => AddForce(new Vector3(x, y, z), ForceMode.Force);
        public void AddForce(float x, float y, float z, ForceMode mode) => AddForce(new Vector3(x, y, z), mode);
        public void AddForce(Vector3 force, ForceMode mode)
        {
            if (m_IsKinematic || !HasBody) return;
            var id = body.id;
            var bi = PhysicsSystems.World.Bodies;
            switch (mode)
            {
                case ForceMode.Force: { var f = PhysicsSystems.N(force); bi.AddForce(ref id, ref f); break; }
                case ForceMode.Acceleration: { var f = PhysicsSystems.N(force * m_Mass); bi.AddForce(ref id, ref f); break; }
                case ForceMode.Impulse: { var f = PhysicsSystems.N(force); bi.AddImpulse(ref id, ref f); break; }
                case ForceMode.VelocityChange: { var f = PhysicsSystems.N(force); bi.AddLinearVelocity(ref id, ref f); break; }
            }
        }
        public void AddRelativeForce(Vector3 force) => AddForce(transform.TransformDirection(force), ForceMode.Force);
        public void AddRelativeForce(Vector3 force, ForceMode mode) => AddForce(transform.TransformDirection(force), mode);
        public void AddTorque(Vector3 torque) => AddTorque(torque, ForceMode.Force);
        public void AddTorque(float x, float y, float z) => AddTorque(new Vector3(x, y, z), ForceMode.Force);
        public void AddTorque(Vector3 torque, ForceMode mode)
        {
            if (m_IsKinematic || !HasBody) return;
            var id = body.id;
            var bi = PhysicsSystems.World.Bodies;
            var t = PhysicsSystems.N(torque);
            switch (mode)
            {
                case ForceMode.Force: bi.AddTorque(ref id, ref t); break;
                case ForceMode.Impulse: bi.AddAngularImpulse(ref id, ref t); break;
                default:
                    // acceleration / velocity change: per unit inertia; approximate with the body's angular velocity directly
                    var w = bi.GetAngularVelocity(ref id);
                    var add = mode == ForceMode.VelocityChange ? t : t * Time.fixedDeltaTime;
                    w += add;
                    bi.SetAngularVelocity(ref id, ref w);
                    break;
            }
        }
        public void AddRelativeTorque(Vector3 torque) => AddTorque(transform.TransformDirection(torque), ForceMode.Force);
        public void AddRelativeTorque(Vector3 torque, ForceMode mode) => AddTorque(transform.TransformDirection(torque), mode);
        public void AddForceAtPosition(Vector3 force, Vector3 position) => AddForceAtPosition(force, position, ForceMode.Force);
        public void AddForceAtPosition(Vector3 force, Vector3 position, ForceMode mode)
        {
            if (m_IsKinematic || !HasBody) return;
            var id = body.id;
            var bi = PhysicsSystems.World.Bodies;
            var p = PhysicsSystems.N(position);
            switch (mode)
            {
                case ForceMode.Force: { var f = PhysicsSystems.N(force); bi.AddForce(ref id, ref f, ref p); break; }
                case ForceMode.Acceleration: { var f = PhysicsSystems.N(force * m_Mass); bi.AddForce(ref id, ref f, ref p); break; }
                case ForceMode.Impulse: { var f = PhysicsSystems.N(force); bi.AddImpulse(ref id, ref f, ref p); break; }
                case ForceMode.VelocityChange: { var f = PhysicsSystems.N(force * m_Mass); bi.AddImpulse(ref id, ref f, ref p); break; }
            }
        }
        public void AddExplosionForce(float explosionForce, Vector3 explosionPosition, float explosionRadius)
            => AddExplosionForce(explosionForce, explosionPosition, explosionRadius, 0f, ForceMode.Force);
        public void AddExplosionForce(float explosionForce, Vector3 explosionPosition, float explosionRadius, float upwardsModifier, ForceMode mode = ForceMode.Force)
        {
            var d = worldCenterOfMass - explosionPosition;
            float dist = d.magnitude;
            if (explosionRadius > 0 && dist > explosionRadius) return;
            float falloff = explosionRadius > 0 ? 1f - dist / explosionRadius : 1f;
            var dir = (dist > 1e-6f ? d / dist : Vector3.up) + Vector3.up * upwardsModifier;
            AddForce(dir.normalized * explosionForce * falloff, mode);
        }

        // ---- sleep ----
        public void Sleep() { if (HasBody) { var id = body.id; PhysicsSystems.World.Bodies.DeactivateBody(ref id); } }
        public void WakeUp() { if (HasBody) { var id = body.id; PhysicsSystems.World.Bodies.ActivateBody(ref id); } }
        public bool IsSleeping() { if (!HasBody) return true; var id = body.id; return !PhysicsSystems.World.Bodies.IsActive(ref id); }

        // ---- queries ----
        public Vector3 ClosestPointOnBounds(Vector3 position)
        {
            bool any = false; Bounds b = default;
            foreach (var c in parts) { if (!c.live) continue; var cb = c.bounds; if (!any) { b = cb; any = true; } else b.Encapsulate(cb); }
            return any ? b.ClosestPoint(position) : position;
        }

        public bool SweepTest(Vector3 direction, out RaycastHit hitInfo) => SweepTest(direction, out hitInfo, float.PositiveInfinity, QueryTriggerInteraction.UseGlobal);
        public bool SweepTest(Vector3 direction, out RaycastHit hitInfo, float maxDistance) => SweepTest(direction, out hitInfo, maxDistance, QueryTriggerInteraction.UseGlobal);
        public bool SweepTest(Vector3 direction, out RaycastHit hitInfo, float maxDistance, QueryTriggerInteraction queryTriggerInteraction)
            => Physics.SweepRigidbody(this, direction, out hitInfo, maxDistance, queryTriggerInteraction);
        public RaycastHit[] SweepTestAll(Vector3 direction) => SweepTestAll(direction, float.PositiveInfinity, QueryTriggerInteraction.UseGlobal);
        public RaycastHit[] SweepTestAll(Vector3 direction, float maxDistance) => SweepTestAll(direction, maxDistance, QueryTriggerInteraction.UseGlobal);
        public RaycastHit[] SweepTestAll(Vector3 direction, float maxDistance, QueryTriggerInteraction queryTriggerInteraction)
            => SweepTest(direction, out var hit, maxDistance, queryTriggerInteraction) ? new[] { hit } : Array.Empty<RaycastHit>();
    }
}
