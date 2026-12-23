using System.Numerics;
using JoltPhysicsSharp;

namespace Kettle.Physics;

public enum ColliderShape { Box, Sphere, Capsule }

/// <summary>A solid shape on its object, scaled with it. Without a <see cref="Rigidbody"/> on the same object it is
/// static (the ground, rocks, walls); with one it moves with the body. Box: <see cref="size"/> is the box; sphere: the
/// diameter is size.x; capsule (upright): the height is size.y and the diameter size.x. A non-uniform scale makes a
/// sphere's radius the largest axis, as in Unity. Unity's typed colliders (<see cref="BoxCollider"/>,
/// <see cref="SphereCollider"/>, <see cref="CapsuleCollider"/>, <see cref="TerrainCollider"/>) are this with the shape fixed.</summary>
public class Collider : Behaviour
{
    /// <summary>A shape made in code instead of <see cref="shape"/> (a terrain's heightfield). Call
    /// <see cref="Rebuild"/> when what it makes changes.</summary>
    public ICollisionShape custom { get => _custom; set { _custom = value; Rebuild(); } }
    ICollisionShape _custom;

    /// <summary>Makes the object's body again before the next step (its custom shape changed).</summary>
    public void Rebuild() => system?.Dirty(entity);

    public ColliderShape shape = ColliderShape.Box;
    /// <summary>Colliders this one passes through (<see cref="Physics.IgnoreCollision"/>); null for none.</summary>
    internal List<Collider> ignoring;
    public Vector3 size = Vector3.One;
    public Vector3 center;
    public float friction = 0.6f;
    public float bounciness;
    /// <summary>A zone, not a solid: nothing collides with it, and queries see it only when they ask for triggers
    /// (<see cref="QueryTriggerInteraction.Collide"/>, or <see cref="Physics.queriesHitTriggers"/>). Kettle sends no
    /// OnTriggerEnter yet. Set it before the next physics step or query after adding the collider (or call
    /// <see cref="Rebuild"/>).</summary>
    public bool isTrigger;

    internal PhysicsSystem system;

    protected override void OnEnable() { system = PhysicsSystem.Of(this); system?.Dirty(entity); }
    protected override void OnDisable() => system?.Dirty(entity);
    protected override void OnDestroy() => system?.Dirty(entity);
    protected override void OnFieldChanged(string field) => system?.Dirty(entity);

    /// <summary>The local axis a capsule stands along (0 X, 1 Y, 2 Z): its <see cref="CapsuleCollider.direction"/>.</summary>
    internal int CapsuleAxis => this is CapsuleCollider { direction: 0 or 2 } cc ? cc.direction : 1;

    /// <summary>How the shape is turned inside the object: a capsule along X or Z is Jolt's upright one, turned.</summary>
    internal Quaternion ShapeTurn => shape != ColliderShape.Capsule ? Quaternion.Identity : CapsuleAxis switch
    {
        0 => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2),   // Y onto X
        2 => Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2),   // Y onto Z
        _ => Quaternion.Identity,
    };

    /// <summary>A capsule's half straight part and radius once the object's <paramref name="scale"/> is applied, as
    /// Unity does: the length takes the scale along its axis, the radius the larger of the other two.</summary>
    internal void CapsuleSize(Vector3 scale, out float half, out float radius)
    {
        var size = Vector3.Abs(this.size);
        int axis = CapsuleAxis;
        float along = axis == 0 ? scale.X : axis == 2 ? scale.Z : scale.Y;
        float across = axis == 0 ? MathF.Max(scale.Y, scale.Z) : axis == 2 ? MathF.Max(scale.X, scale.Y) : MathF.Max(scale.X, scale.Z);
        radius = 0.5f * size.X * across;
        half = MathF.Max(0, 0.5f * size.Y * along - radius);
    }

    /// <summary>The box around the shape in world space (a custom shape's is a point at the object).</summary>
    public virtual Bounds bounds
    {
        get
        {
            var m = transform.localToWorldMatrix;
            var local = Vector3.Abs(size);
            if (custom != null) local = Vector3.Zero;
            else if (shape == ColliderShape.Sphere) local = new Vector3(local.X);
            else if (shape == ColliderShape.Capsule)
            {
                float r2 = local.X, h = MathF.Max(local.Y, local.X);
                int axis = CapsuleAxis;
                local = new Vector3(axis == 0 ? h : r2, axis == 1 ? h : r2, axis == 2 ? h : r2);
            }
            var e = local * 0.5f;
            var b = new Bounds(Vector3.Transform(center, m), Vector3.Zero);
            for (int i = 0; i < 8; i++)
                b.Encapsulate(Vector3.Transform(center + new Vector3((i & 1) != 0 ? e.X : -e.X, (i & 2) != 0 ? e.Y : -e.Y, (i & 4) != 0 ? e.Z : -e.Z), m));
            return b;
        }
    }

    /// <summary>The point of this collider nearest <paramref name="position"/> (the point itself when inside), in world
    /// space; a custom shape (a terrain) gives the point back, as Unity does for shapes it can't answer for.</summary>
    public virtual Vector3 ClosestPoint(Vector3 position)
    {
        if (custom != null) return position;
        var t = transform;
        var size = Vector3.Abs(this.size);
        switch (shape)
        {
            case ColliderShape.Sphere:
            {
                var s = Vector3.Abs(t.lossyScale);
                float r = 0.5f * size.X * MathF.Max(s.X, MathF.Max(s.Y, s.Z));
                var c = t.TransformPoint(center);
                var d = position - c;
                float len = d.Length();
                return len <= r ? position : c + d * (r / len);
            }
            case ColliderShape.Capsule:
            {
                CapsuleSize(Vector3.Abs(t.lossyScale), out float half, out float r);
                var c = t.TransformPoint(center);
                var up = Vector3.Normalize(t.TransformDirection(CapsuleAxis switch { 0 => Vector3.UnitX, 2 => Vector3.UnitZ, _ => Vector3.UnitY }));
                float along = Math.Clamp(Vector3.Dot(position - c, up), -half, half);
                var onAxis = c + up * along;
                var d = position - onAxis;
                float len = d.Length();
                return len <= r ? position : onAxis + d * (r / len);
            }
            default:
            {
                // in the box's own space (scale included), clamped to its faces, and back
                var m = t.localToWorldMatrix;
                if (!Matrix4x4.Invert(m, out var inv)) return position;
                var local = Vector3.Transform(position, inv);
                var e = size * 0.5f;
                var clamped = Vector3.Clamp(local, center - e, center + e);
                return clamped == local ? position : Vector3.Transform(clamped, m);
            }
        }
    }

    /// <summary>The point of <see cref="bounds"/> nearest <paramref name="position"/>.</summary>
    public Vector3 ClosestPointOnBounds(Vector3 position) => bounds.ClosestPoint(position);

    /// <summary>The rigidbody whose body this collider is part of: its object's, or the nearest above it (Unity's
    /// compound bodies), or null.</summary>
    public Rigidbody attachedRigidbody
    {
        get
        {
            for (var e = entity; e != null; e = e.parent)
                if (e.GetComponent<Rigidbody>() is { isActiveAndEnabled: true } r) return r;
            return null;
        }
    }
}

/// <summary>Unity's BoxCollider: a <see cref="Collider"/> that is a box of <see cref="Collider.size"/>.</summary>
public sealed class BoxCollider : Collider
{
    public BoxCollider() { shape = ColliderShape.Box; }
}

/// <summary>Unity's SphereCollider: a <see cref="Collider"/> that is a ball of <see cref="radius"/>.</summary>
public sealed class SphereCollider : Collider
{
    public SphereCollider() { shape = ColliderShape.Sphere; }
    public float radius { get => size.X * 0.5f; set { size = new Vector3(value * 2); Rebuild(); } }
}

/// <summary>Unity's CapsuleCollider: a <see cref="Collider"/> that is an upright capsule of <see cref="radius"/> and
/// <see cref="height"/> (end to end), standing along its object's <see cref="direction"/> axis.</summary>
public sealed class CapsuleCollider : Collider
{
    public CapsuleCollider() { shape = ColliderShape.Capsule; size = new Vector3(1, 2, 1); }
    public float radius { get => size.X * 0.5f; set { size = new Vector3(value * 2, size.Y, value * 2); Rebuild(); } }
    public float height { get => size.Y; set { size = new Vector3(size.X, value, size.Z); Rebuild(); } }
    int dir = 1;
    /// <summary>The local axis the capsule stands along: 0 X, 1 Y (the default), 2 Z.</summary>
    public int direction { get => dir; set { dir = value; Rebuild(); } }
}

/// <summary>Unity's TerrainCollider: the <see cref="Collider"/> a terrain adds for its heightfield (a custom shape).</summary>
public sealed class TerrainCollider : Collider { }

/// <summary>
/// Unity's MeshCollider: the triangles of a mesh made in code (<see cref="sharedMesh"/>) or of a collision mesh file
/// (<see cref="mesh"/>, which the converter writes for Unity's), as a static surface; <see cref="convex"/> wraps them
/// in their hull instead, which is also what a moving rigidbody gets (Jolt, like Unity, moves no hollow meshes).
/// A ray passes through a triangle from behind, as Unity's do by default.
/// </summary>
public sealed class MeshCollider : Collider, ICollisionShape
{
    /// <summary>A collision mesh file (<c>.kcol</c>) in the project, read once per runtime.</summary>
    public string mesh;
    public bool convex;

    ITriangleSource source;
    /// <summary>A mesh made in code (Unity's <c>sharedMesh</c>); it wins over <see cref="mesh"/>. Set it again after
    /// changing the mesh, as in Unity.</summary>
    public ITriangleSource sharedMesh { get => source; set { source = value; Rebuild(); } }

    readonly List<Vector3> points = new();
    readonly List<int> indices = new();
    object read;
    int readVersion = -1;

    /// <summary>The triangles in the object's space (unscaled): from the code mesh, else the file.</summary>
    internal bool Triangles(out List<Vector3> p, out List<int> i)
    {
        p = points; i = indices;
        object want = (object)source ?? mesh;
        int version = source?.TriangleVersion ?? 0;
        if (!ReferenceEquals(want, read) || version != readVersion)
        {
            points.Clear(); indices.Clear();
            if (source != null) source.GetTriangles(points, indices);
            else if (!string.IsNullOrEmpty(mesh) && (system ?? PhysicsSystem.Current)?.CollisionMesh(mesh) is { } file)
            {
                points.AddRange(file.Positions);
                indices.AddRange(file.Indices);
            }
            read = want; readVersion = version;
        }
        return points.Count > 0 && indices.Count >= 3;
    }

    Shape ICollisionShape.MakeShape(Vector3 scale) => ((ICollisionShape)this).PrepareShape(scale)();

    // the triangles copied out here; the hull or the mesh's tree made from them by the work, on any thread
    Func<Shape> ICollisionShape.PrepareShape(Vector3 scale)
    {
        if (!Triangles(out var p, out var idx)) return static () => Shapes.Sphere(Shapes.MinSize);
        var scaled = new Vector3[p.Count];
        int fine = 0;
        for (int i = 0; i < scaled.Length; i++) if (Sane.Offset(scaled[i] = p[i] * scale) == scaled[i]) fine++;
        bool hull = convex || attachedRigidbody is { isKinematic: false };
        if (hull)
        {
            if (fine < scaled.Length) scaled = Array.FindAll(scaled, static v => Sane.Offset(v) == v);
            return () =>
            {
                using var hs = new ConvexHullShapeSettings(scaled, Shapes.ConvexRadius);
                return Shapes.Made(hs.Create(), "a mesh's hull");
            };
        }
        // a negative scale turns the triangles inside out: swap two corners to keep their fronts outside
        bool flip = scale.X * scale.Y * scale.Z < 0;
        var tris = new IndexedTriangle[idx.Count / 3];
        int kept = 0;
        for (int t = 0; t < tris.Length; t++)
        {
            int a = idx[3 * t], b = idx[3 * t + 1], c = idx[3 * t + 2];
            // a corner that isn't there or is nowhere (a mesh made in code): Jolt would read past the corners
            if ((uint)a >= (uint)scaled.Length || (uint)b >= (uint)scaled.Length || (uint)c >= (uint)scaled.Length) continue;
            if (fine < scaled.Length && !(Sane.Offset(scaled[a]) == scaled[a] && Sane.Offset(scaled[b]) == scaled[b] && Sane.Offset(scaled[c]) == scaled[c])) continue;
            tris[kept++] = flip ? new IndexedTriangle(a, c, b, 0, 0) : new IndexedTriangle(a, b, c, 0, 0);
        }
        if (kept == 0) return static () => Shapes.Sphere(Shapes.MinSize);
        if (fine < scaled.Length) for (int i = 0; i < scaled.Length; i++) scaled[i] = Sane.Offset(scaled[i]);
        return () =>
        {
            using var ms = new MeshShapeSettings(scaled.AsSpan(), tris.AsSpan(0, kept));
            ms.Sanitize();
            return Shapes.Made(ms.Create(), "a mesh's triangles");
        };
    }

    /// <summary>The box around the triangles in world space.</summary>
    public override Bounds bounds
    {
        get
        {
            var m = transform.localToWorldMatrix;
            if (!Triangles(out var p, out _)) return new Bounds(Vector3.Transform(Vector3.Zero, m), Vector3.Zero);
            var b = new Bounds(Vector3.Transform(p[0], m), Vector3.Zero);
            for (int i = 1; i < p.Count; i++) b.Encapsulate(Vector3.Transform(p[i], m));
            return b;
        }
    }

    /// <summary>Unity answers this for convex meshes only (others give the point back); Kettle's convex answer is the
    /// nearest point of the bounds, close for the boxy hulls Bards uses.</summary>
    public override Vector3 ClosestPoint(Vector3 position) => convex ? bounds.ClosestPoint(position) : position;
}

/// <summary>A collision mesh file (<c>.kcol</c>): "KCOL", version 1, the vertex and index counts, then the positions
/// (three floats each) and the indices (three per triangle), little-endian. The converter writes one per Unity mesh
/// a MeshCollider uses.</summary>
public sealed class CollisionMesh
{
    public Vector3[] Positions = [];
    public int[] Indices = [];

    public static byte[] Write(CollisionMesh m)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("KCOL"u8); w.Write(1); w.Write(m.Positions.Length); w.Write(m.Indices.Length);
        foreach (var p in m.Positions) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }
        foreach (var i in m.Indices) w.Write(i);
        w.Flush();
        return ms.ToArray();
    }

    public static CollisionMesh Read(byte[] bytes, string path)
    {
        using var r = new BinaryReader(new MemoryStream(bytes));
        if (bytes.Length < 16 || !bytes.AsSpan(0, 4).SequenceEqual("KCOL"u8)) throw new FormatException($"{path} isn't a collision mesh");
        r.ReadBytes(4);
        int version = r.ReadInt32();
        if (version != 1) throw new FormatException($"{path}: collision mesh version {version} (this Kettle reads 1)");
        int vc = r.ReadInt32(), ic = r.ReadInt32();
        if (vc < 0 || ic < 0 || 16L + 12L * vc + 4L * ic > bytes.Length) throw new FormatException($"{path} is cut short");
        var m = new CollisionMesh { Positions = new Vector3[vc], Indices = new int[ic] };
        for (int i = 0; i < vc; i++) m.Positions[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        for (int i = 0; i < ic; i++)
        {
            int x = r.ReadInt32();
            if ((uint)x >= (uint)vc) throw new FormatException($"{path}: index {x} past its {vc} vertices");
            m.Indices[i] = x;
        }
        return m;
    }
}

/// <summary>Makes a collision shape in code (sizes already scaled by <paramref name="scale"/>, the object's).</summary>
public interface ICollisionShape
{
    Shape MakeShape(Vector3 scale);

    /// <summary>For a shape that takes a while to make (a mesh's tree, a heightfield): reads what it needs now, on the
    /// main thread, and returns the work that makes it, which may run on a worker beside others (a scene's load makes
    /// them all at once). Null: it's made with <see cref="MakeShape"/>.</summary>
    Func<Shape> PrepareShape(Vector3 scale) => null;
}

public enum ForceMode { Force, Acceleration, Impulse, VelocityChange }

/// <summary>Makes its object's colliders one moving body: pushed by gravity and contacts (dynamic) or moved by its
/// transform (kinematic). The body writes its pose to the transform after every physics step; moving the transform
/// yourself teleports it.</summary>
/// <summary>Unity's smoothing of a body's drawn position between physics steps.</summary>
public enum RigidbodyInterpolation { None, Interpolate, Extrapolate }

/// <summary>Unity's axes a body may not move or turn along (flags).</summary>
[Flags]
public enum RigidbodyConstraints
{
    None = 0, FreezePositionX = 2, FreezePositionY = 4, FreezePositionZ = 8, FreezeRotationX = 16, FreezeRotationY = 32,
    FreezeRotationZ = 64, FreezePosition = 14, FreezeRotation = 112, FreezeAll = 126,
}

/// <summary>Unity's sweep settings: any of the continuous ones sweeps the body (<see cref="Rigidbody.continuous"/>).</summary>
public enum CollisionDetectionMode { Discrete, Continuous, ContinuousDynamic, ContinuousSpeculative }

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
    /// <summary>Axes the body may not move or turn along. Freezing all of them makes it kinematic.</summary>
    public RigidbodyConstraints constraints { get => frozen; set { if (frozen == value) return; frozen = value; system?.Dirty(entity); } }
    [SerializeField] RigidbodyConstraints frozen;
    /// <summary>Off: the body moves (and is moved) but touches nothing, and queries still see it.</summary>
    public bool detectCollisions { get => !ghost; set { if (ghost == !value) return; ghost = !value; system?.Dirty(entity); } }
    [SerializeField] bool ghost;
    public CollisionDetectionMode collisionDetectionMode
    {
        get => continuous ? sweepMode : CollisionDetectionMode.Discrete;
        set { sweepMode = value; bool on = value != CollisionDetectionMode.Discrete; if (on == continuous) return; continuous = on; system?.Dirty(entity); }
    }
    CollisionDetectionMode sweepMode = CollisionDetectionMode.ContinuousDynamic;

    internal PhysicsSystem system;
    internal PhysicsSystem.Part body;

    protected override void OnEnable() { system = PhysicsSystem.Of(this); system?.Dirty(entity); }
    protected override void OnDisable() => system?.Dirty(entity);
    protected override void OnDestroy() => system?.Dirty(entity);
    protected override void OnFieldChanged(string field) => system?.Dirty(entity);

    BodyID Id { get { system?.Sync(); return body?.id ?? default; } }
    bool Live => system != null && !Id.IsInvalid && body != null;

    /// <summary>Unity 6's name (its older <c>velocity</c>).</summary>
    public Vector3 linearVelocity
    {
        get => Live ? system.World.Bodies.GetLinearVelocity(Id) : Vector3.Zero;
        set { if (Sane.Fine(value) && Live) system.World.Bodies.SetLinearVelocity(Id, value); }
    }

    public Vector3 angularVelocity
    {
        get => Live ? system.World.Bodies.GetAngularVelocity(Id) : Vector3.Zero;
        set { if (Sane.Fine(value) && Live) system.World.Bodies.SetAngularVelocity(Id, value); }
    }

    /// <summary>Where the body is; setting it teleports the body (and its transform) there.</summary>
    public Vector3 position
    {
        get => Live ? system.World.Bodies.GetPosition(Id) : transform.position;
        set
        {
            if (!Sane.Fine(value)) return;
            transform.position = value;
            if (Live) system.World.Bodies.SetPosition(Id, value, Activation.Activate);
        }
    }

    public Quaternion rotation
    {
        get => Live ? system.World.Bodies.GetRotation(Id) : transform.rotation;
        set
        {
            if (!Sane.Fine(value)) return;
            value = Sane.Unit(value);
            transform.rotation = value;
            if (Live) system.World.Bodies.SetRotation(Id, value, Activation.Activate);
        }
    }

    public bool IsSleeping() => !Live || !system.World.Bodies.IsActive(Id);
    public void WakeUp() { if (Live) system.World.Bodies.ActivateBody(Id); }

    public void AddForce(Vector3 force, ForceMode mode = ForceMode.Force)
    {
        if (!Sane.Fine(force) || !Live || isKinematic) return;
        var bi = system.World.Bodies;
        var id = Id;
        switch (mode)
        {
            case ForceMode.Force: bi.AddForce(id, force); break;
            case ForceMode.Acceleration: bi.AddForce(id, force * Sane.Within(mass, 1e-4f, 1e9f, 1)); break;
            case ForceMode.Impulse: bi.AddImpulse(id, force); break;
            case ForceMode.VelocityChange: bi.AddLinearVelocity(id, force); break;
        }
        bi.ActivateBody(id);
    }

    public void AddTorque(Vector3 torque)
    {
        if (!Sane.Fine(torque) || !Live || isKinematic) return;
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

/// <summary>Unity's Physics: queries against the running game's world, and its settings.</summary>
public static partial class Physics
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
        if (s == null || !Aim(origin, direction, ref maxDistance)) return false;
        s.Sync();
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
        if (s == null || !Aim(origin, direction, ref maxDistance)) return false;
        s.Sync();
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
        if (s == null || !Sane.Fine(position)) return false;
        s.Sync();
        s.Mask.Mask = layerMask;
        return s.World.CollideShape(QueryShapes.Sphere(radius), Vector3.One, Matrix4x4.CreateTranslation(position), Collect.Any, Triggers(queryTriggerInteraction), s.Mask) > 0;
    }

    /// <summary>Whether a cast can go: from a place, some way, over a distance (cut to <see cref="Infinity"/>). One from
    /// or towards NaN finds nothing.</summary>
    static bool Aim(Vector3 origin, Vector3 direction, ref float maxDistance)
    {
        maxDistance = MathF.Min(maxDistance, Infinity);
        return Sane.Fine(origin) && Sane.Fine(direction) && direction.LengthSquared() >= 1e-12f && maxDistance >= 0;
    }

    /// <summary>Whether queries that don't say (<see cref="QueryTriggerInteraction.UseGlobal"/>) see triggers; true, as
    /// in Unity.</summary>
    public static bool queriesHitTriggers = true;

    static bool Triggers(QueryTriggerInteraction q) => q == QueryTriggerInteraction.Collide || (q == QueryTriggerInteraction.UseGlobal && queriesHitTriggers);

    /// <summary>Every collider along the ray, up to the array's length, in no set order; how many were written.</summary>
    public static int RaycastNonAlloc(Vector3 origin, Vector3 direction, RaycastHit[] results, float maxDistance = Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        var s = PhysicsSystem.Current;
        if (s == null || results == null || !Aim(origin, direction, ref maxDistance)) return 0;
        s.Sync();
        var dir = Vector3.Normalize(direction);
        s.Mask.Mask = layerMask;
        int n = s.World.CastRay(origin, dir * maxDistance, Collect.All, Triggers(queryTriggerInteraction), s.Mask);
        return Fill(s, results, n, maxDistance, dir);
    }

    /// <summary>Every collider a swept sphere touches, up to the array's length. Those it starts inside have distance
    /// 0, point zero and the normal against the sweep, as in Unity.</summary>
    public static int SphereCastNonAlloc(Vector3 origin, float radius, Vector3 direction, RaycastHit[] results, float maxDistance = Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        => PhysicsSystem.Current == null ? 0 : Sweep(QueryShapes.Sphere(radius), Matrix4x4.CreateTranslation(origin), direction, results, maxDistance, layerMask, queryTriggerInteraction);

    /// <summary>Every collider a swept box touches, up to the array's length (as <see cref="SphereCastNonAlloc"/>).</summary>
    public static int BoxCastNonAlloc(Vector3 center, Vector3 halfExtents, Vector3 direction, RaycastHit[] results, Quaternion orientation, float maxDistance = Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        => PhysicsSystem.Current == null ? 0 : Sweep(QueryShapes.Box(Vector3.Abs(halfExtents)), Matrix4x4.CreateFromQuaternion(Sane.Unit(orientation)) * Matrix4x4.CreateTranslation(center), direction, results, maxDistance, layerMask, queryTriggerInteraction);
    public static int BoxCastNonAlloc(Vector3 center, Vector3 halfExtents, Vector3 direction, RaycastHit[] results)
        => BoxCastNonAlloc(center, halfExtents, direction, results, Quaternion.Identity);

    static int Sweep(JoltPhysicsSharp.Shape shape, Matrix4x4 start, Vector3 direction, RaycastHit[] results, float maxDistance, int layerMask, QueryTriggerInteraction q)
    {
        var s = PhysicsSystem.Current;
        if (s == null || results == null || !Aim(start.Translation, direction, ref maxDistance)) return 0;
        s.Sync();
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
        => PhysicsSystem.Current == null ? 0 : Overlap(QueryShapes.Sphere(radius), Matrix4x4.CreateTranslation(position), results, layerMask, queryTriggerInteraction);

    /// <summary>The colliders touching a box, each once, up to the array's length.</summary>
    public static int OverlapBoxNonAlloc(Vector3 center, Vector3 halfExtents, Collider[] results, Quaternion orientation, int layerMask = AllLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        => PhysicsSystem.Current == null ? 0 : Overlap(QueryShapes.Box(Vector3.Abs(halfExtents)), Matrix4x4.CreateFromQuaternion(Sane.Unit(orientation)) * Matrix4x4.CreateTranslation(center), results, layerMask, queryTriggerInteraction);
    public static int OverlapBoxNonAlloc(Vector3 center, Vector3 halfExtents, Collider[] results)
        => OverlapBoxNonAlloc(center, halfExtents, results, Quaternion.Identity);

    static int Overlap(JoltPhysicsSharp.Shape shape, Matrix4x4 at, Collider[] results, int layerMask, QueryTriggerInteraction q)
    {
        var s = PhysicsSystem.Current;
        if (s == null || results == null || !Sane.Fine(at.Translation)) return 0;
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
    /// scene's colliders and bodies load and save, nothing moves). <paramref name="projectRoot"/> is where mesh
    /// colliders' files are found.</summary>
    public static PhysicsSystem Register(Runtime runtime, bool simulate = true, string projectRoot = null)
    {
        runtime.Types.Register<Collider>();
        runtime.Types.Register<BoxCollider>();
        runtime.Types.Register<SphereCollider>();
        runtime.Types.Register<CapsuleCollider>();
        runtime.Types.Register<TerrainCollider>();
        runtime.Types.Register<MeshCollider>();
        runtime.Types.Register<Rigidbody>();
        return simulate ? runtime.Add(new PhysicsSystem(runtime) { ContentRoot = projectRoot }) : null;
    }

    /// <summary>Whether Jolt's native code is here: a library beside the program on desktops and Android; on iOS and
    /// the browser, linked into the app (from our Kettle.Jolt.Native packages), which only a first call can tell.</summary>
    public static bool Available => OperatingSystem.IsIOS() || OperatingSystem.IsBrowser()
        ? PhysicsWorld.InitFoundation()
        : System.Runtime.InteropServices.NativeLibrary.TryLoad("joltc", typeof(JoltPhysicsSharp.Foundation).Assembly, null, out _);
}
