using System.Numerics;
using JoltPhysicsSharp;

namespace Kettle.Physics;

/// <summary>
/// The runtime's physics: one Jolt world (made when the first collider appears), stepped after FixedUpdate. Each object
/// with colliders is one body ("part"): static without a Rigidbody, else kinematic or dynamic. Changes to colliders
/// and rigidbodies mark their object; marked objects are rebuilt before the next step or query. Dynamic bodies write
/// their pose to the transform after each step; a transform moved since then (a script or a command) teleports the
/// body. Static bodies follow commands that move them; a static collider a script moves needs a kinematic Rigidbody
/// (as in Unity). Steps and queries allocate nothing.
/// </summary>
public sealed class PhysicsSystem : IRuntimeSystem, IDisposable
{
    /// <summary>The world that <see cref="Physics"/> queries: the last system made or stepped.</summary>
    public static PhysicsSystem Current { get; private set; }

    public readonly Runtime Runtime;
    PhysicsWorld world;
    public PhysicsWorld World => world ??= new PhysicsWorld(16384);
    public bool HasWorld => world != null;

    readonly Dictionary<Entity, Part> parts = new();
    readonly List<Part> moving = new();
    readonly List<Entity> dirty = new();
    readonly HashSet<Entity> dirtySet = new();
    readonly List<Collider> found = new();
    readonly List<(Shape, Vector3, Quaternion)> compound = new();
    internal readonly LayerFilter Mask = new();

    public int Bodies => parts.Count;
    public long Steps { get; private set; }

    public PhysicsSystem(Runtime runtime) { Runtime = runtime; Current = this; }

    internal static PhysicsSystem Of(Behaviour b) => b.scene?.runtime.System<PhysicsSystem>();

    /// <summary>One body: an object's enabled colliders, and its rigidbody if it has one.</summary>
    public sealed class Part
    {
        internal Entity entity;
        internal BodyID id;
        internal Motion motion;
        internal int layer;   // the object's layer when the body was made
        internal Rigidbody rb;
        internal Collider[] colliders;
        internal int bits;
        internal Vector3 lastPos;
        internal Quaternion lastRot;
        internal readonly List<Shape> shapes = new();

        public Entity Entity => entity;
        public Motion Motion => motion;
        /// <summary>The collider a query's sub-shape belongs to.</summary>
        public Collider Collider(uint subShape)
        {
            if (colliders.Length == 1) return colliders[0];
            uint i = subShape & ((1u << bits) - 1);
            return colliders[Math.Min((int)i, colliders.Length - 1)];
        }
    }

    internal sealed class LayerFilter : IHitFilter
    {
        public int Mask = ~0;
        public bool Accept(object owner, uint subShape)
            => owner is Part p && (Mask & (1 << p.entity.layer)) != 0;
    }

    // ---- changes ----

    internal void Dirty(Entity e)
    {
        if (e == null || !dirtySet.Add(e)) return;
        dirty.Add(e);
    }

    /// <summary>Rebuilds every marked object's body now (before a step, and before any query).</summary>
    public void Sync()
    {
        Current = this;
        if (dirty.Count == 0) return;
        for (int i = 0; i < dirty.Count; i++) Build(dirty[i]);
        dirty.Clear();
        dirtySet.Clear();
        world?.OptimizeIfNeeded();
    }

    void Remove(Entity e)
    {
        if (!parts.Remove(e, out var p)) return;
        World.DestroyBody(p.id);
        foreach (var s in p.shapes) s.Dispose();
        if (p.rb != null && p.rb.body == p) p.rb.body = null;
        if (p.motion != Motion.Static) moving.Remove(p);
    }

    void Build(Entity e)
    {
        Remove(e);
        if (e.destroyed || e.scene == null || !Runtime.Scenes.Contains(e.scene)) return;
        found.Clear();
        e.GetComponents(found);
        for (int i = found.Count - 1; i >= 0; i--) if (!found[i].isActiveAndEnabled) found.RemoveAt(i);
        if (found.Count == 0) return;
        var rb = e.GetComponent<Rigidbody>();
        if (rb != null && !rb.isActiveAndEnabled) rb = null;

        _ = World;   // Jolt must be set up before any shape is made
        var t = e.transform;
        var scale = Vector3.Abs(t.lossyScale);
        var p = new Part { entity = e, rb = rb, colliders = found.ToArray() };
        p.motion = rb == null ? Motion.Static : rb.isKinematic ? Motion.Kinematic : Motion.Dynamic;
        Shape shape;
        compound.Clear();
        foreach (var c in p.colliders)
        {
            var s = ShapeOf(c, scale);
            p.shapes.Add(s);
            compound.Add((s, c.center * scale, Quaternion.Identity));
        }
        if (compound.Count == 1)
        {
            shape = Shapes.Place(compound[0].Item1, compound[0].Item2, Quaternion.Identity);
            if (shape != compound[0].Item1) p.shapes.Add(shape);
        }
        else
        {
            shape = Shapes.MutableCompound(compound);
            p.shapes.Add(shape);
            p.bits = Shapes.CompoundBits(compound.Count);
        }

        var first = p.colliders[0];
        var d = new BodyDesc
        {
            Motion = p.motion,
            Layer = Layers.Make(e.layer, false, p.motion != Motion.Static, false),
            Friction = first.friction,
            Restitution = first.bounciness,
            GravityFactor = 1,
        };
        if (rb != null)
        {
            d.Mass = MathF.Max(1e-4f, rb.mass);
            d.LinearDamping = rb.drag;
            d.AngularDamping = rb.angularDrag;
            d.GravityFactor = rb.useGravity ? 1 : 0;
            d.ContinuousCollision = rb.continuous;
        }
        p.layer = e.layer;
        p.lastPos = t.position;
        p.lastRot = t.rotation;
        p.id = World.CreateBody(shape, p.lastPos, p.lastRot, d, p);
        parts[e] = p;
        if (rb != null) rb.body = p;
        if (p.motion != Motion.Static) moving.Add(p);
    }

    static Shape ShapeOf(Collider c, Vector3 scale)
    {
        if (c.custom != null && c.custom.MakeShape(scale) is { } made) return made;
        var size = Vector3.Abs(c.size);
        switch (c.shape)
        {
            case ColliderShape.Sphere:
                return Shapes.Sphere(0.5f * size.X * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z)));
            case ColliderShape.Capsule:
            {
                float r = 0.5f * size.X * MathF.Max(scale.X, scale.Z);
                float half = MathF.Max(0, 0.5f * size.Y * scale.Y - r);
                return Shapes.CapsuleY(half, r);
            }
            default:
                return Shapes.Box(0.5f * size * scale);
        }
    }

    // ---- the loop ----

    public void FixedStep(float dt)
    {
        // a script moved an object to another layer: its body is made again in that layer
        foreach (var kv in parts) if (kv.Value.layer != kv.Key.layer) Dirty(kv.Key);
        Sync();
        if (world == null || parts.Count == 0) return;
        var bi = world.Bodies;
        for (int i = 0; i < moving.Count; i++)
        {
            var p = moving[i];
            var t = p.entity.transform;
            var pos = t.position; var rot = t.rotation;
            if (p.motion == Motion.Kinematic)
            {
                if (pos != p.lastPos || rot != p.lastRot || bi.IsActive(p.id)) bi.MoveKinematic(p.id, pos, rot, dt);
                p.lastPos = pos; p.lastRot = rot;
            }
            else if (pos != p.lastPos || rot != p.lastRot)
                bi.SetPositionAndRotation(p.id, pos, rot, Activation.Activate);
        }
        world.Step(dt);
        Steps++;
        for (int i = 0; i < moving.Count; i++)
        {
            var p = moving[i];
            if (p.motion != Motion.Dynamic || !bi.IsActive(p.id)) continue;
            var t = p.entity.transform;
            t.position = bi.GetPosition(p.id);
            t.rotation = bi.GetRotation(p.id);
            p.lastPos = t.position; p.lastRot = t.rotation;
        }
    }

    public void FieldWritten(Behaviour b, string field)
    {
        if (b is Transform t && world != null) Moved(t.entity, field == "localScale" || field == "parent");
    }

    /// <summary>A command moved an object: its static bodies (and its children's) follow; a new scale rebuilds them.</summary>
    void Moved(Entity e, bool rebuild)
    {
        if (parts.TryGetValue(e, out var p))
        {
            if (rebuild) Dirty(e);
            else if (p.motion == Motion.Static)
            {
                p.lastPos = e.transform.position; p.lastRot = e.transform.rotation;
                world.Bodies.SetPositionAndRotation(p.id, p.lastPos, p.lastRot, Activation.DontActivate);
            }
        }
        for (int i = 0; i < e.children.Count; i++) Moved(e.children[i], rebuild);
    }

    public void SceneUnloaded(LiveScene scene) => Sync();

    public void Dispose()
    {
        if (Current == this) Current = null;
        if (world == null) return;
        foreach (var p in parts.Values) foreach (var s in p.shapes) s.Dispose();
        parts.Clear(); moving.Clear();
        world.Dispose();
        world = null;
    }
}
