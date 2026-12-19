using System.Numerics;
using JoltPhysicsSharp;

namespace Kettle.Physics;

public enum ColliderShape { Box, Sphere, Capsule }

/// <summary>A solid shape on its object, scaled with it. Without a <see cref="Rigidbody"/> on the same object it is
/// static (the ground, rocks, walls); with one it moves with the body. Box: <see cref="size"/> is the box; sphere: the
/// diameter is size.x; capsule (upright): the height is size.y and the diameter size.x. A non-uniform scale makes a
/// sphere's radius the largest axis, as in Unity.</summary>
public sealed class Collider : Behaviour
{
    /// <summary>A shape made in code instead of <see cref="shape"/> (a terrain's heightfield). Call
    /// <see cref="Rebuild"/> when what it makes changes.</summary>
    public ICollisionShape custom { get => _custom; set { _custom = value; Rebuild(); } }
    ICollisionShape _custom;

    /// <summary>Makes the object's body again before the next step (its custom shape changed).</summary>
    public void Rebuild() => system?.Dirty(entity);

    public ColliderShape shape = ColliderShape.Box;
    public Vector3 size = Vector3.One;
    public Vector3 center;
    public float friction = 0.6f;
    public float bounciness;

    internal PhysicsSystem system;

    protected override void OnEnable() { system = PhysicsSystem.Of(this); system?.Dirty(entity); }
    protected override void OnDisable() => system?.Dirty(entity);
    protected override void OnDestroy() => system?.Dirty(entity);
    protected override void OnFieldChanged(string field) => system?.Dirty(entity);

    /// <summary>The box around the shape in world space (a custom shape's is a point at the object).</summary>
    public Bounds bounds
    {
        get
        {
            var m = transform.localToWorldMatrix;
            var local = Vector3.Abs(size);
            if (custom != null) local = Vector3.Zero;
            else if (shape == ColliderShape.Sphere) local = new Vector3(local.X);
            else if (shape == ColliderShape.Capsule) local = new Vector3(local.X, MathF.Max(local.Y, local.X), local.X);
            var e = local * 0.5f;
            var b = new Bounds(Vector3.Transform(center, m), Vector3.Zero);
            for (int i = 0; i < 8; i++)
                b.Encapsulate(Vector3.Transform(center + new Vector3((i & 1) != 0 ? e.X : -e.X, (i & 2) != 0 ? e.Y : -e.Y, (i & 4) != 0 ? e.Z : -e.Z), m));
            return b;
        }
    }

    public Rigidbody attachedRigidbody { get { var r = GetComponent<Rigidbody>(); return r != null && r.isActiveAndEnabled ? r : null; } }
}

/// <summary>Makes a collision shape in code (sizes already scaled by <paramref name="scale"/>, the object's).</summary>
public interface ICollisionShape
{
    Shape MakeShape(Vector3 scale);
}

public enum ForceMode { Force, Acceleration, Impulse, VelocityChange }

/// <summary>Makes its object's colliders one moving body: pushed by gravity and contacts (dynamic) or moved by its
/// transform (kinematic). The body writes its pose to the transform after every physics step; moving the transform
/// yourself teleports it.</summary>
/// <summary>Unity's smoothing of a body's drawn position between physics steps.</summary>
public enum RigidbodyInterpolation { None, Interpolate, Extrapolate }

public sealed class Rigidbody : Behaviour
{
    public float mass = 1;
    public bool useGravity = true;
    public bool isKinematic;
    /// <summary>Linear damping, per second.</summary>
    public float drag;
    public float angularDrag = 0.05f;
    /// <summary>Sweep fast bodies so they don't pass through thin colliders.</summary>
    public bool continuous;
    /// <summary>Kept: Kettle steps physics on the frame's fixed steps and draws where the body is.</summary>
    public RigidbodyInterpolation interpolation;

    internal PhysicsSystem system;
    internal PhysicsSystem.Part body;

    protected override void OnEnable() { system = PhysicsSystem.Of(this); system?.Dirty(entity); }
    protected override void OnDisable() => system?.Dirty(entity);
    protected override void OnDestroy() => system?.Dirty(entity);
    protected override void OnFieldChanged(string field) => system?.Dirty(entity);

    BodyID Id { get { system?.Sync(); return body?.id ?? default; } }
    bool Live => Id.IsInvalid == false && system != null;

    /// <summary>Unity 6's name (its older <c>velocity</c>).</summary>
    public Vector3 linearVelocity
    {
        get => Live ? system.World.Bodies.GetLinearVelocity(Id) : Vector3.Zero;
        set { if (Live) system.World.Bodies.SetLinearVelocity(Id, value); }
    }

    public Vector3 angularVelocity
    {
        get => Live ? system.World.Bodies.GetAngularVelocity(Id) : Vector3.Zero;
        set { if (Live) system.World.Bodies.SetAngularVelocity(Id, value); }
    }

    /// <summary>Where the body is; setting it teleports the body (and its transform) there.</summary>
    public Vector3 position
    {
        get => Live ? system.World.Bodies.GetPosition(Id) : transform.position;
        set
        {
            transform.position = value;
            if (Live) system.World.Bodies.SetPosition(Id, value, Activation.Activate);
        }
    }

    public Quaternion rotation
    {
        get => Live ? system.World.Bodies.GetRotation(Id) : transform.rotation;
        set
        {
            transform.rotation = value;
            if (Live) system.World.Bodies.SetRotation(Id, value, Activation.Activate);
        }
    }

    public bool IsSleeping() => !Live || !system.World.Bodies.IsActive(Id);
    public void WakeUp() { if (Live) system.World.Bodies.ActivateBody(Id); }

    public void AddForce(Vector3 force, ForceMode mode = ForceMode.Force)
    {
        if (!Live || isKinematic) return;
        var bi = system.World.Bodies;
        var id = Id;
        switch (mode)
        {
            case ForceMode.Force: bi.AddForce(id, force); break;
            case ForceMode.Acceleration: bi.AddForce(id, force * mass); break;
            case ForceMode.Impulse: bi.AddImpulse(id, force); break;
            case ForceMode.VelocityChange: bi.AddLinearVelocity(id, force); break;
        }
        bi.ActivateBody(id);
    }

    public void AddTorque(Vector3 torque)
    {
        if (!Live || isKinematic) return;
        system.World.Bodies.AddTorque(Id, torque);
        system.World.Bodies.ActivateBody(Id);
    }

    /// <summary>Kinematic bodies: moves there over the next physics step (pushing what's in the way).</summary>
    public void MovePosition(Vector3 to) => transform.position = to;
    public void MoveRotation(Quaternion to) => transform.rotation = to;
}

/// <summary>What a query hit.</summary>
public struct RaycastHit
{
    public Vector3 point;
    public Vector3 normal;
    public float distance;
    public Collider collider;
    public Transform transform => collider?.transform;
    public Rigidbody rigidbody => collider?.attachedRigidbody;
}

/// <summary>Queries against the physics world of the running game (Unity's names). They see bodies as of the last
/// step, plus anything added or changed since. Main thread only; nothing allocates.</summary>
/// <summary>Whether a query hits triggers (Unity's names). Kettle's colliders aren't triggers yet, so only Collide
/// differs, and only once they are.</summary>
public enum QueryTriggerInteraction { UseGlobal, Ignore, Collide }

public static class Physics
{
    public const float Infinity = 20000f;
    /// <summary>Layer 2, "Ignore Raycast": left out of queries by default, as in Unity.</summary>
    public const int IgnoreRaycastLayer = 1 << 2;
    public const int DefaultRaycastLayers = ~IgnoreRaycastLayer;
    public const int AllLayers = ~0;
    public static Vector3 gravity
    {
        get => PhysicsSystem.Current?.World.Gravity ?? new Vector3(0, -9.81f, 0);
        set { if (PhysicsSystem.Current != null) PhysicsSystem.Current.World.Gravity = value; }
    }

    public static bool Raycast(Vector3 origin, Vector3 direction, float maxDistance = Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        => Raycast(origin, direction, out _, maxDistance, layerMask, queryTriggerInteraction);

    public static bool Raycast(Vector3 origin, Vector3 direction, out RaycastHit hit, float maxDistance = Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        hit = default;
        var s = PhysicsSystem.Current;
        if (s == null || direction.LengthSquared() < 1e-12f) return false;
        s.Sync();
        maxDistance = MathF.Min(maxDistance, Infinity);
        var dir = Vector3.Normalize(direction);
        s.Mask.Mask = layerMask;
        if (s.World.CastRay(origin, dir * maxDistance, Collect.Closest, Triggers(queryTriggerInteraction), s.Mask) == 0) return false;
        ref var h = ref s.World.Hits[0];
        var part = (PhysicsSystem.Part)h.Owner;
        hit.point = h.Point; hit.normal = h.Normal; hit.distance = h.Fraction * maxDistance;
        hit.collider = part.Collider(h.SubShape);
        return true;
    }

    /// <summary>A sphere swept along a direction; the first collider it touches.</summary>
    public static bool SphereCast(Vector3 origin, float radius, Vector3 direction, out RaycastHit hit, float maxDistance = Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        hit = default;
        var s = PhysicsSystem.Current;
        if (s == null || direction.LengthSquared() < 1e-12f) return false;
        s.Sync();
        maxDistance = MathF.Min(maxDistance, Infinity);
        var dir = Vector3.Normalize(direction);
        s.Mask.Mask = layerMask;
        if (s.World.CastShape(QueryShapes.Sphere(radius), Matrix4x4.CreateTranslation(origin), dir * maxDistance, Collect.Closest, Triggers(queryTriggerInteraction), s.Mask, skipInitialOverlaps: true) == 0) return false;
        ref var h = ref s.World.Hits[0];
        var part = (PhysicsSystem.Part)h.Owner;
        hit.point = h.Point; hit.normal = h.Normal; hit.distance = h.Fraction * maxDistance;
        hit.collider = part.Collider(h.SubShape);
        return true;
    }

    /// <summary>Whether any collider overlaps the sphere.</summary>
    public static bool CheckSphere(Vector3 position, float radius, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        var s = PhysicsSystem.Current;
        if (s == null) return false;
        s.Sync();
        s.Mask.Mask = layerMask;
        return s.World.CollideShape(QueryShapes.Sphere(radius), Vector3.One, Matrix4x4.CreateTranslation(position), Collect.Any, Triggers(queryTriggerInteraction), s.Mask) > 0;
    }

    static bool Triggers(QueryTriggerInteraction q) => q == QueryTriggerInteraction.Collide;

    /// <summary>Every collider along the ray, up to the array's length, in no set order; how many were written.</summary>
    public static int RaycastNonAlloc(Vector3 origin, Vector3 direction, RaycastHit[] results, float maxDistance = Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        var s = PhysicsSystem.Current;
        if (s == null || results == null || direction.LengthSquared() < 1e-12f) return 0;
        s.Sync();
        maxDistance = MathF.Min(maxDistance, Infinity);
        var dir = Vector3.Normalize(direction);
        s.Mask.Mask = layerMask;
        int n = s.World.CastRay(origin, dir * maxDistance, Collect.All, Triggers(queryTriggerInteraction), s.Mask);
        return Fill(s, results, n, maxDistance, dir);
    }

    /// <summary>Every collider a swept sphere touches, up to the array's length. Those it starts inside have distance
    /// 0, point zero and the normal against the sweep, as in Unity.</summary>
    public static int SphereCastNonAlloc(Vector3 origin, float radius, Vector3 direction, RaycastHit[] results, float maxDistance = Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        => Sweep(QueryShapes.Sphere(radius), Matrix4x4.CreateTranslation(origin), direction, results, maxDistance, layerMask, queryTriggerInteraction);

    /// <summary>Every collider a swept box touches, up to the array's length (as <see cref="SphereCastNonAlloc"/>).</summary>
    public static int BoxCastNonAlloc(Vector3 center, Vector3 halfExtents, Vector3 direction, RaycastHit[] results, Quaternion orientation, float maxDistance = Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        => Sweep(QueryShapes.Box(Vector3.Abs(halfExtents)), Matrix4x4.CreateFromQuaternion(orientation) * Matrix4x4.CreateTranslation(center), direction, results, maxDistance, layerMask, queryTriggerInteraction);
    public static int BoxCastNonAlloc(Vector3 center, Vector3 halfExtents, Vector3 direction, RaycastHit[] results)
        => BoxCastNonAlloc(center, halfExtents, direction, results, Quaternion.Identity);

    static int Sweep(JoltPhysicsSharp.Shape shape, Matrix4x4 start, Vector3 direction, RaycastHit[] results, float maxDistance, int layerMask, QueryTriggerInteraction q)
    {
        var s = PhysicsSystem.Current;
        if (s == null || results == null || direction.LengthSquared() < 1e-12f) return 0;
        s.Sync();
        maxDistance = MathF.Min(maxDistance, Infinity);
        var dir = Vector3.Normalize(direction);
        s.Mask.Mask = layerMask;
        int n = s.World.CastShape(shape, start, dir * maxDistance, Collect.All, Triggers(q), s.Mask);
        return Fill(s, results, n, maxDistance, dir);
    }

    static int Fill(PhysicsSystem s, RaycastHit[] results, int n, float maxDistance, Vector3 dir)
    {
        int count = Math.Min(n, results.Length);
        for (int i = 0; i < count; i++)
        {
            ref var h = ref s.World.Hits[i];
            var part = (PhysicsSystem.Part)h.Owner;
            bool inside = h.Fraction <= 0;
            results[i] = new RaycastHit
            {
                point = inside ? Vector3.Zero : h.Point,
                normal = inside ? -dir : h.Normal,
                distance = h.Fraction * maxDistance,
                collider = part.Collider(h.SubShape),
            };
        }
        return count;
    }

    /// <summary>The colliders touching a sphere, each once, up to the array's length; how many were written.</summary>
    public static int OverlapSphereNonAlloc(Vector3 position, float radius, Collider[] results, int layerMask = AllLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        => Overlap(QueryShapes.Sphere(radius), Matrix4x4.CreateTranslation(position), results, layerMask, queryTriggerInteraction);

    /// <summary>The colliders touching a box, each once, up to the array's length.</summary>
    public static int OverlapBoxNonAlloc(Vector3 center, Vector3 halfExtents, Collider[] results, Quaternion orientation, int layerMask = AllLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        => Overlap(QueryShapes.Box(Vector3.Abs(halfExtents)), Matrix4x4.CreateFromQuaternion(orientation) * Matrix4x4.CreateTranslation(center), results, layerMask, queryTriggerInteraction);
    public static int OverlapBoxNonAlloc(Vector3 center, Vector3 halfExtents, Collider[] results)
        => OverlapBoxNonAlloc(center, halfExtents, results, Quaternion.Identity);

    static int Overlap(JoltPhysicsSharp.Shape shape, Matrix4x4 at, Collider[] results, int layerMask, QueryTriggerInteraction q)
    {
        var s = PhysicsSystem.Current;
        if (s == null || results == null) return 0;
        s.Sync();
        s.Mask.Mask = layerMask;
        int n = s.World.CollideShape(shape, Vector3.One, at, Collect.All, Triggers(q), s.Mask);
        int count = 0;
        for (int i = 0; i < n && count < results.Length; i++)
        {
            ref var h = ref s.World.Hits[i];
            var c = ((PhysicsSystem.Part)h.Owner).Collider(h.SubShape);
            if (Array.IndexOf(results, c, 0, count) < 0) results[count++] = c;
        }
        return count;
    }

    public static void IgnoreLayerCollision(int a, int b, bool ignore = true) => PhysicsSystem.Current?.World.SetLayerCollision(a, b, !ignore);
    public static bool GetIgnoreLayerCollision(int a, int b) => !(PhysicsSystem.Current?.World.GetLayerCollision(a, b) ?? true);
}

/// <summary>Registers the module with a runtime: its components and the system that steps the world.</summary>
public static class PhysicsModule
{
    /// <summary>Registers the components, and with <paramref name="simulate"/> the system (null without it: the
    /// scene's colliders and bodies load and save, nothing moves).</summary>
    public static PhysicsSystem Register(Runtime runtime, bool simulate = true)
    {
        runtime.Types.Register<Collider>();
        runtime.Types.Register<Rigidbody>();
        return simulate ? runtime.Add(new PhysicsSystem(runtime)) : null;
    }

    /// <summary>Whether Jolt's native library loads here (iOS has no NuGet build of it yet).</summary>
    public static bool Available =>
        System.Runtime.InteropServices.NativeLibrary.TryLoad("joltc", typeof(JoltPhysicsSharp.Foundation).Assembly, null, out _);
}
