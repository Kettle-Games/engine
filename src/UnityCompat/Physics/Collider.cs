using System;
using JoltPhysicsSharp;
using Kettle.Compat;
using Kettle.Physics;
using NVec3 = System.Numerics.Vector3;

namespace UnityEngine
{
    /// <summary>
    /// Base of the colliders. Settings live in fields named like Unity's YAML (m_IsTrigger...) so scenes load
    /// into them directly. A collider joins the physics world when it is enabled on an active GameObject
    /// (OnEngineEnable) and leaves when disabled; any change is queued and applied before the next
    /// simulation step or query (PhysicsSystems.Flush).
    /// </summary>
    public partial class Collider
    {
        [SerializeField] internal bool m_Enabled = true;
        [SerializeField] internal bool m_IsTrigger;
        [SerializeField] internal PhysicsMaterial m_Material;
        [SerializeField] internal LayerMask m_IncludeLayers;
        [SerializeField] internal LayerMask m_ExcludeLayers;
        [SerializeField] internal int m_LayerOverridePriority;
        [SerializeField] internal bool m_ProvidesContacts;
        internal float contactOffsetValue = 0.01f;

        // ---- runtime (never serialized or copied) ----
        internal PhysBody body;            // the Jolt body holding this collider (its own, or its rigidbody's)
        internal Rigidbody resolvedRb;     // the rigidbody it was attached to at the last rebuild
        internal Shape localShape;         // shape in this transform's space: scale baked, centre applied
        internal Vector3 bakedScale;       // lossyScale the shape was built with
        internal Vector3 localBoundsCenter, localBoundsExtents;  // AABB in this transform's (unscaled) space
        internal Vector3 relPos; internal Quaternion relRot = Quaternion.identity;   // pose inside the rigidbody's body
        internal int partVersion = -1;     // transform version last seen by the sync (rigidbody parts)
        internal bool queued;              // waiting in PhysicsSystems' dirty set

        public bool enabled
        {
            get => m_Enabled;
            set
            {
                if (m_Enabled == value) return;
                m_Enabled = value;
                Lifecycle.EnabledChanged(this);
            }
        }
        internal override bool EngineEnabled => m_Enabled;

        public bool isTrigger { get => m_IsTrigger; set { if (m_IsTrigger == value) return; m_IsTrigger = value; Changed(); } }
        public PhysicsMaterial sharedMaterial { get => m_Material; set { m_Material = value; Changed(); } }
        /// <summary>Unity instantiates a per-collider copy here; we share it (Bards never edits it).</summary>
        public PhysicsMaterial material { get => m_Material; set { m_Material = value; Changed(); } }
        public float contactOffset { get => contactOffsetValue; set => contactOffsetValue = Mathf.Max(0f, value); }
        public LayerMask includeLayers { get => m_IncludeLayers; set => m_IncludeLayers = value; }
        public LayerMask excludeLayers { get => m_ExcludeLayers; set => m_ExcludeLayers = value; }
        public int layerOverridePriority { get => m_LayerOverridePriority; set => m_LayerOverridePriority = value; }
        public bool providesContacts { get => m_ProvidesContacts; set => m_ProvidesContacts = value; }
        public bool hasModifiableContacts { get; set; }

        /// <summary>The nearest Rigidbody on this GameObject or above it.</summary>
        public Rigidbody attachedRigidbody
        {
            get
            {
                if (live && (object)body != null) return resolvedRb;
                return FindRigidbody();
            }
        }

        internal Rigidbody FindRigidbody()
        {
            for (var t = transform; t != null; t = t.parentRef)
            {
                var comps = t.go.components;
                for (int i = 0; i < comps.Count; i++)
                    if (comps[i] is Rigidbody rb && !rb.destroyed) return rb;
            }
            return null;
        }

        /// <summary>A setting that shapes the collider changed: rebuild it before the next step/query.</summary>
        internal void Changed() { if (live) PhysicsSystems.MarkDirty(this); }

        internal override void OnEngineEnable() => PhysicsSystems.MarkDirty(this);
        internal override void OnEngineDisable() { PhysicsSystems.ForgetIgnores(this); PhysicsSystems.MarkDirty(this); }
        internal override void OnEngineDestroy() => PhysicsSystems.MarkDirty(this);

        internal override void CopyTo(Component target, Cloner.Map map) => Cloner.CopySerialized(this, target, map);

        // ---- shape ----
        /// <summary>Builds localShape (+ local bounds) for the given lossy scale. Null shape = nothing to collide with.</summary>
        internal virtual Shape BuildShape(Vector3 scale) => null;

        internal void Rebuild()
        {
            var s = transform.lossyScale;
            bakedScale = s;
            localBoundsCenter = Vector3.zero; localBoundsExtents = Vector3.zero;
            localShape = BuildShape(s);
        }

        internal static Vector3 Abs(Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
        internal static float MaxAbs(Vector3 v) => Mathf.Max(Mathf.Abs(v.x), Mathf.Max(Mathf.Abs(v.y), Mathf.Abs(v.z)));

        // ---- pose as physics sees it ----
        /// <summary>World pose of this collider's transform in the physics world (the body's simulated pose for rigidbody parts).</summary>
        internal void PhysicsPose(out Vector3 pos, out Quaternion rot)
        {
            var b = body;
            if ((object)b != null && (object)b.rb != null)
            {
                pos = b.simPos + b.simRot * relPos;
                rot = b.simRot * relRot;
                return;
            }
            var t = transform;
            pos = t.position; rot = t.rotation;
        }

        public Bounds bounds
        {
            get
            {
                if (!live) return new Bounds(Vector3.zero, Vector3.zero);
                PhysicsSystems.FlushIfDirty();
                if ((object)body == null) return new Bounds(Vector3.zero, Vector3.zero);
                PhysicsPose(out var p, out var r);
                return WorldBounds(p, r);
            }
        }

        internal Bounds WorldBounds(Vector3 p, Quaternion r)
        {
            var m = Matrix4x4.Rotate(r);
            var c = p + r * localBoundsCenter;
            var e = localBoundsExtents;
            var we = new Vector3(
                Mathf.Abs(m.m00) * e.x + Mathf.Abs(m.m01) * e.y + Mathf.Abs(m.m02) * e.z,
                Mathf.Abs(m.m10) * e.x + Mathf.Abs(m.m11) * e.y + Mathf.Abs(m.m12) * e.z,
                Mathf.Abs(m.m20) * e.x + Mathf.Abs(m.m21) * e.y + Mathf.Abs(m.m22) * e.z);
            return new Bounds(c, we * 2f);
        }

        public Vector3 ClosestPointOnBounds(Vector3 position) => bounds.ClosestPoint(position);

        /// <summary>Closest point on the collider to `position` (the position itself when inside). Convex colliders only, like Unity.</summary>
        public Vector3 ClosestPoint(Vector3 position)
        {
            if (!live) return position;
            PhysicsSystems.FlushIfDirty();
            if ((object)body == null) return position;
            PhysicsPose(out var p, out var r);
            return ClosestPointAt(position, p, r);
        }

        /// <summary>Closest point with this collider's transform at pose (p, r). Subclasses do it analytically.</summary>
        internal virtual Vector3 ClosestPointAt(Vector3 position, Vector3 p, Quaternion r)
            => PhysicsSystems.ClosestPointGeneric(this, position);

        public bool Raycast(Ray ray, out RaycastHit hitInfo, float maxDistance) => Physics.RaycastCollider(this, ray, out hitInfo, maxDistance);
    }

    public partial class BoxCollider : Collider
    {
        [SerializeField] internal Vector3 m_Size = Vector3.one;
        [SerializeField] internal Vector3 m_Center;

        public Vector3 size { get => m_Size; set { if (m_Size.Equals(value)) return; m_Size = value; Changed(); } }
        public Vector3 center { get => m_Center; set { if (m_Center.Equals(value)) return; m_Center = value; Changed(); } }

        internal override Shape BuildShape(Vector3 scale)
        {
            var c = Vector3.Scale(m_Center, scale);
            var half = Abs(Vector3.Scale(m_Size, scale)) * 0.5f;
            localBoundsCenter = c; localBoundsExtents = half;
            return Shapes.Place(Shapes.Box(PhysicsSystems.N(half)), PhysicsSystems.N(c), System.Numerics.Quaternion.Identity);
        }

        internal override Vector3 ClosestPointAt(Vector3 position, Vector3 p, Quaternion r)
        {
            var local = Quaternion.Inverse(r) * (position - p) - localBoundsCenter;
            var e = localBoundsExtents;
            var q = new Vector3(Mathf.Clamp(local.x, -e.x, e.x), Mathf.Clamp(local.y, -e.y, e.y), Mathf.Clamp(local.z, -e.z, e.z));
            return p + r * (q + localBoundsCenter);
        }
    }

    public partial class SphereCollider : Collider
    {
        [SerializeField] internal float m_Radius = 0.5f;
        [SerializeField] internal Vector3 m_Center;

        public float radius { get => m_Radius; set { if (m_Radius == value) return; m_Radius = value; Changed(); } }
        public Vector3 center { get => m_Center; set { if (m_Center.Equals(value)) return; m_Center = value; Changed(); } }

        internal override Shape BuildShape(Vector3 scale)
        {
            var c = Vector3.Scale(m_Center, scale);
            float rad = Mathf.Abs(m_Radius) * MaxAbs(scale);
            localBoundsCenter = c; localBoundsExtents = new Vector3(rad, rad, rad);
            return Shapes.Place(Shapes.Sphere(rad), PhysicsSystems.N(c), System.Numerics.Quaternion.Identity);
        }

        internal override Vector3 ClosestPointAt(Vector3 position, Vector3 p, Quaternion r)
        {
            var c = p + r * localBoundsCenter;
            float rad = localBoundsExtents.x;
            var d = position - c;
            float m = d.magnitude;
            return m <= rad ? position : c + d * (rad / m);
        }
    }

    public partial class CapsuleCollider : Collider
    {
        [SerializeField] internal float m_Radius = 0.5f;
        [SerializeField] internal float m_Height = 2f;
        [SerializeField] internal int m_Direction = 1;
        [SerializeField] internal Vector3 m_Center;
        internal float capsuleHalf, capsuleRadius;   // built: half the straight part, radius (world units)

        public float radius { get => m_Radius; set { if (m_Radius == value) return; m_Radius = value; Changed(); } }
        public float height { get => m_Height; set { if (m_Height == value) return; m_Height = value; Changed(); } }
        public int direction { get => m_Direction; set { if (m_Direction == value) return; m_Direction = value; Changed(); } }
        public Vector3 center { get => m_Center; set { if (m_Center.Equals(value)) return; m_Center = value; Changed(); } }

        internal static Vector3 Axis(int d) => d == 0 ? Vector3.right : d == 2 ? Vector3.forward : Vector3.up;

        internal override Shape BuildShape(Vector3 scale)
        {
            var s = Abs(scale);
            int d = Mathf.Clamp(m_Direction, 0, 2);
            float axisScale = d == 0 ? s.x : d == 2 ? s.z : s.y;
            float radScale = d == 0 ? Mathf.Max(s.y, s.z) : d == 2 ? Mathf.Max(s.x, s.y) : Mathf.Max(s.x, s.z);
            float rad = Mathf.Abs(m_Radius) * radScale;
            float h = Mathf.Abs(m_Height) * axisScale;
            float half = Mathf.Max(0f, h * 0.5f - rad);
            capsuleHalf = half; capsuleRadius = rad;
            var c = Vector3.Scale(m_Center, scale);
            localBoundsCenter = c;
            var ext = new Vector3(rad, rad, rad);
            if (d == 0) ext.x += half; else if (d == 2) ext.z += half; else ext.y += half;
            localBoundsExtents = ext;
            var rot = d == 0 ? System.Numerics.Quaternion.CreateFromAxisAngle(NVec3.UnitZ, MathF.PI / 2)
                    : d == 2 ? System.Numerics.Quaternion.CreateFromAxisAngle(NVec3.UnitX, MathF.PI / 2)
                    : System.Numerics.Quaternion.Identity;
            return Shapes.Place(Shapes.CapsuleY(half, rad), PhysicsSystems.N(c), rot);
        }

        internal override Vector3 ClosestPointAt(Vector3 position, Vector3 p, Quaternion r)
        {
            var c = p + r * localBoundsCenter;
            var axis = r * Axis(Mathf.Clamp(m_Direction, 0, 2));
            var a = c - axis * capsuleHalf;
            var b = c + axis * capsuleHalf;
            var ab = b - a;
            float t = ab.sqrMagnitude > 1e-12f ? Mathf.Clamp01(Vector3.Dot(position - a, ab) / ab.sqrMagnitude) : 0f;
            var onSeg = a + ab * t;
            var d = position - onSeg;
            float m = d.magnitude;
            return m <= capsuleRadius ? position : onSeg + d * (capsuleRadius / m);
        }
    }

    public partial class MeshCollider : Collider
    {
        [SerializeField] internal Mesh m_Mesh;
        [SerializeField] internal bool m_Convex;
        [SerializeField] internal MeshColliderCookingOptions m_CookingOptions = (MeshColliderCookingOptions)30;

        /// <summary>Like Unity, the mesh is read ("cooked") when assigned; later edits to it need a reassignment.</summary>
        public Mesh sharedMesh { get => m_Mesh; set { m_Mesh = value; Changed(); } }
        public bool convex { get => m_Convex; set { if (m_Convex == value) return; m_Convex = value; Changed(); } }
        public MeshColliderCookingOptions cookingOptions { get => m_CookingOptions; set => m_CookingOptions = value; }

        internal override Shape BuildShape(Vector3 scale)
        {
            if ((object)m_Mesh == null || m_Mesh.destroyed) return null;
            if (PhysicsMeshSource.Get == null) { Kettle.Log.NotYet("MeshCollider (no PhysicsMeshSource hook)"); return null; }
            var (verts, tris, _) = PhysicsMeshSource.Get(m_Mesh);
            if (verts == null || verts.Length == 0) return null;
            var v = new NVec3[verts.Length];
            var min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var max = -min;
            for (int i = 0; i < verts.Length; i++)
            {
                var w = Vector3.Scale(verts[i], scale);
                v[i] = PhysicsSystems.N(w);
                min = Vector3.Min(min, w); max = Vector3.Max(max, w);
            }
            localBoundsCenter = (min + max) * 0.5f;
            localBoundsExtents = (max - min) * 0.5f;
            if (m_Convex || tris == null || tris.Length < 3)
            {
                var hull = Shapes.ConvexHull(v);
                if (hull != null) return hull;
                // flat or degenerate: a thin box over its bounds
                return Shapes.Place(Shapes.Box(PhysicsSystems.N(localBoundsExtents)), PhysicsSystems.N(localBoundsCenter), System.Numerics.Quaternion.Identity);
            }
            bool flip = scale.x * scale.y * scale.z < 0f;
            return Shapes.Mesh(v, tris, tris.Length, flip);
        }

        internal override Vector3 ClosestPointAt(Vector3 position, Vector3 p, Quaternion r)
        {
            if (!m_Convex) { Debug.LogWarning("Physics.ClosestPoint can only be used with a BoxCollider, SphereCollider, CapsuleCollider and a convex MeshCollider."); return position; }
            return PhysicsSystems.ClosestPointGeneric(this, position);
        }
    }
}
