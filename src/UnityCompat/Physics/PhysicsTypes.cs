using System;

namespace UnityEngine
{
    public enum QueryTriggerInteraction { UseGlobal = 0, Ignore = 1, Collide = 2 }

    public enum ForceMode { Force = 0, Acceleration = 5, Impulse = 1, VelocityChange = 2 }

    [Flags]
    public enum RigidbodyConstraints
    {
        None = 0,
        FreezePositionX = 2, FreezePositionY = 4, FreezePositionZ = 8,
        FreezeRotationX = 16, FreezeRotationY = 32, FreezeRotationZ = 64,
        FreezePosition = 14, FreezeRotation = 112, FreezeAll = 126,
    }

    public enum RigidbodyInterpolation { None = 0, Interpolate = 1, Extrapolate = 2 }

    public enum CollisionDetectionMode { Discrete = 0, Continuous = 1, ContinuousDynamic = 2, ContinuousSpeculative = 3 }

    public enum RigidbodySleepMode { NeverSleep = 0, StartAwake = 1, StartAsleep = 2 }

    public enum PhysicsMaterialCombine { Average = 0, Minimum = 2, Multiply = 1, Maximum = 3 }

    public enum SimulationMode { FixedUpdate = 0, Update = 1, Script = 2 }

    [Flags]
    public enum MeshColliderCookingOptions
    {
        None = 0,
        CookForFasterSimulation = 2,
        EnableMeshCleaning = 4,
        WeldColocatedVertices = 8,
        UseFastMidphase = 16,
        DisableMeshCleaning = 32,
    }

    /// <summary>A query hit. point/normal/distance are settable like Unity's.</summary>
    public struct RaycastHit
    {
        internal Vector3 m_Point;
        internal Vector3 m_Normal;
        internal float m_Distance;
        internal Vector2 m_UV;
        internal int m_FaceID;
        internal Vector3 m_Bary;
        internal Collider m_Collider;

        public Vector3 point { get => m_Point; set => m_Point = value; }
        public Vector3 normal { get => m_Normal; set => m_Normal = value; }
        public float distance { get => m_Distance; set => m_Distance = value; }
        public Vector3 barycentricCoordinate { get => m_Bary; set => m_Bary = value; }
        public int triangleIndex => m_FaceID;
        public Collider collider => m_Collider;
        public int colliderInstanceID => m_Collider != null ? m_Collider.GetInstanceID() : 0;
        public Rigidbody rigidbody => m_Collider != null ? m_Collider.attachedRigidbody : null;
        public Transform transform
        {
            get
            {
                if (m_Collider == null) return null;
                var rb = m_Collider.attachedRigidbody;
                return rb != null ? rb.transform : m_Collider.transform;
            }
        }
        public Vector2 textureCoord { get { Kettle.Log.NotYet("RaycastHit.textureCoord"); return m_UV; } }
        public Vector2 textureCoord2 { get { Kettle.Log.NotYet("RaycastHit.textureCoord2"); return m_UV; } }
        public Vector2 lightmapCoord { get { Kettle.Log.NotYet("RaycastHit.lightmapCoord"); return m_UV; } }
    }

    /// <summary>Surface properties of colliders (Assets/*.physicMaterial: PhysicsMaterial in Unity 6).</summary>
    public class PhysicsMaterial : Object
    {
        [SerializeField] internal float m_DynamicFriction = 0.6f;
        [SerializeField] internal float m_StaticFriction = 0.6f;
        [SerializeField] internal float m_Bounciness;
        [SerializeField] internal PhysicsMaterialCombine m_FrictionCombine = PhysicsMaterialCombine.Average;
        [SerializeField] internal PhysicsMaterialCombine m_BounceCombine = PhysicsMaterialCombine.Average;

        public PhysicsMaterial() { }
        public PhysicsMaterial(string name) { this.name = name; }

        public float dynamicFriction { get => m_DynamicFriction; set => m_DynamicFriction = value; }
        public float staticFriction { get => m_StaticFriction; set => m_StaticFriction = value; }
        public float bounciness { get => m_Bounciness; set => m_Bounciness = value; }
        public PhysicsMaterialCombine frictionCombine { get => m_FrictionCombine; set => m_FrictionCombine = value; }
        public PhysicsMaterialCombine bounceCombine { get => m_BounceCombine; set => m_BounceCombine = value; }
    }
}
