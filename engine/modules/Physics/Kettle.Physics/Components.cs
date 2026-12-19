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
    /// <summary>0–31; which layers collide is <see cref="Physics.IgnoreLayerCollision"/>.</summary>
    public int layer;

    internal PhysicsSystem system;

    protected override void OnEnable() { system = PhysicsSystem.Of(this); system?.Dirty(entity); }
    protected override void OnDisable() => system?.Dirty(entity);
    protected override void OnDestroy() => system?.Dirty(entity);
    protected override void OnFieldChanged(string field) => system?.Dirty(entity);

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

    public Vector3 position => Live ? system.World.Bodies.GetPosition(Id) : transform.position;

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
public static class Physics
{
    public const float Infinity = 20000f;
    public static Vector3 gravity
    {
        get => PhysicsSystem.Current?.World.Gravity ?? new Vector3(0, -9.81f, 0);
        set { if (PhysicsSystem.Current != null) PhysicsSystem.Current.World.Gravity = value; }
    }

    public static bool Raycast(Vector3 origin, Vector3 direction, float maxDistance = Infinity, int layerMask = ~0)
        => Raycast(origin, direction, out _, maxDistance, layerMask);

    public static bool Raycast(Vector3 origin, Vector3 direction, out RaycastHit hit, float maxDistance = Infinity, int layerMask = ~0)
    {
        hit = default;
        var s = PhysicsSystem.Current;
        if (s == null || direction.LengthSquared() < 1e-12f) return false;
        s.Sync();
        maxDistance = MathF.Min(maxDistance, Infinity);
        var dir = Vector3.Normalize(direction);
        s.Mask.Mask = layerMask;
        if (s.World.CastRay(origin, dir * maxDistance, Collect.Closest, false, s.Mask) == 0) return false;
        ref var h = ref s.World.Hits[0];
        var part = (PhysicsSystem.Part)h.Owner;
        hit.point = h.Point; hit.normal = h.Normal; hit.distance = h.Fraction * maxDistance;
        hit.collider = part.Collider(h.SubShape);
        return true;
    }

    /// <summary>A sphere swept along a direction; the first collider it touches.</summary>
    public static bool SphereCast(Vector3 origin, float radius, Vector3 direction, out RaycastHit hit, float maxDistance = Infinity, int layerMask = ~0)
    {
        hit = default;
        var s = PhysicsSystem.Current;
        if (s == null || direction.LengthSquared() < 1e-12f) return false;
        s.Sync();
        maxDistance = MathF.Min(maxDistance, Infinity);
        var dir = Vector3.Normalize(direction);
        s.Mask.Mask = layerMask;
        if (s.World.CastShape(QueryShapes.Sphere(radius), Matrix4x4.CreateTranslation(origin), dir * maxDistance, Collect.Closest, false, s.Mask, skipInitialOverlaps: true) == 0) return false;
        ref var h = ref s.World.Hits[0];
        var part = (PhysicsSystem.Part)h.Owner;
        hit.point = h.Point; hit.normal = h.Normal; hit.distance = h.Fraction * maxDistance;
        hit.collider = part.Collider(h.SubShape);
        return true;
    }

    /// <summary>Whether any collider overlaps the sphere.</summary>
    public static bool CheckSphere(Vector3 position, float radius, int layerMask = ~0)
    {
        var s = PhysicsSystem.Current;
        if (s == null) return false;
        s.Sync();
        s.Mask.Mask = layerMask;
        return s.World.CollideShape(QueryShapes.Sphere(radius), Vector3.One, Matrix4x4.CreateTranslation(position), Collect.Any, false, s.Mask) > 0;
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
