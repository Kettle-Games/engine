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
    readonly Dictionary<Entity, Part> triggerParts = new();   // an object's trigger colliders: a sensor body of their own
    readonly List<Collider> solids = new(), triggers = new();
    readonly List<Part> moving = new();
    readonly List<Entity> dirty = new();
    readonly HashSet<Entity> dirtySet = new();
    readonly List<Collider> found = new();
    readonly List<(Shape, Vector3, Quaternion)> compound = new();
    internal readonly LayerFilter Mask = new();

    public int Bodies => parts.Count;

    void IRuntimeSystem.Census(Action<string, long> add)
    {
        add("bodies", parts.Count);
        add("trigger bodies", triggerParts.Count);
        add("colliders", solids.Count + triggers.Count);
    }
    public long Steps { get; private set; }

    public PhysicsSystem(Runtime runtime) { Runtime = runtime; Current = this; }

    /// <summary>The project's folder: where mesh colliders' files are read from.</summary>
    public string ContentRoot;
    readonly Dictionary<string, CollisionMesh> collisionMeshes = new(StringComparer.Ordinal);

    /// <summary>A collision mesh file, read once (null, with a warning, if it can't be).</summary>
    public CollisionMesh CollisionMesh(string path)
    {
        if (collisionMeshes.TryGetValue(path, out var known)) return known;
        CollisionMesh m = null;
        try { m = Kettle.Physics.CollisionMesh.Read(File.ReadAllBytes(Path.Combine(ContentRoot ?? "", path)), path); }
        catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException) { Log.Warn($"collision mesh {path}: {e.Message}"); }
        collisionMeshes[path] = m;
        return m;
    }

    internal static PhysicsSystem Of(Behaviour b) => b.scene?.runtime.System<PhysicsSystem>();

    /// <summary>One body: an object's enabled colliders, and its rigidbody if it has one.</summary>
    public sealed class Part
    {
        internal Entity entity;
        internal BodyID id;
        internal Motion motion;
        internal bool rigid;   // a shape Jolt moves only as kinematic (a heightfield, a mesh made in code)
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

    /// <summary>Keeps only one collider's hits (<see cref="Physics.ComputePenetration"/>).</summary>
    internal sealed class OnlyFilter : IHitFilter
    {
        public Part Part;
        public Collider Collider;
        public bool Accept(object owner, uint subShape) => ReferenceEquals(owner, Part) && ReferenceEquals(Part.Collider(subShape), Collider);
    }
    internal readonly OnlyFilter Only = new();

    /// <summary>The body a collider is part of now, or null (disabled, or not yet built).</summary>
    public Part PartOf(Collider c)
    {
        if (c.entity == null) return null;
        var table = c.isTrigger ? triggerParts : parts;
        if (table.TryGetValue(c.entity, out var p) && Array.IndexOf(p.colliders, c) >= 0) return p;
        // a collider under a rigidbody is part of that body
        return OwnerOf(c.entity) is { } owner && table.TryGetValue(owner, out p) && Array.IndexOf(p.colliders, c) >= 0 ? p : null;
    }

    /// <summary>A collider's shape for a query, its center offset apart: a cached one for boxes, spheres and capsules,
    /// a new one (<paramref name="owned"/>: the caller disposes it) for the rest.</summary>
    internal Shape QueryShapeOf(Collider c, out Vector3 offset, out bool owned)
    {
        var scale = Vector3.Abs(c.transform.lossyScale);
        offset = c.center * scale;
        owned = false;
        _ = World;
        if ((c.custom ?? c as ICollisionShape) == null)
        {
            var size = Vector3.Abs(c.size);
            switch (c.shape)
            {
                case ColliderShape.Sphere: return QueryShapes.Sphere(0.5f * size.X * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z)));
                case ColliderShape.Capsule:
                {
                    c.CapsuleSize(scale, out float half, out float r);
                    var turn = c.ShapeTurn;
                    if (turn == Quaternion.Identity) return QueryShapes.CapsuleY(half, r);
                    owned = true;   // a lying capsule: turned in a shape of its own, let go after the query
                    return Shapes.Place(QueryShapes.CapsuleY(half, r), Vector3.Zero, turn);   // the cached capsule inside
                }
                default: return QueryShapes.Box(0.5f * size * scale);
            }
        }
        owned = true;
        return ShapeOf(c, scale);
    }

    bool watchingIgnores;

    /// <summary>Starts checking contacts against colliders' ignore lists (from the first IgnoreCollision on).</summary>
    internal void WatchIgnores()
    {
        if (watchingIgnores) return;
        watchingIgnores = true;
        World.System.OnContactValidate += Validate;
    }

    // From the step's worker threads: reads the ignore lists only (scripts change them between steps).
    ValidateResult Validate(JoltPhysicsSharp.PhysicsSystem system, in Body body1, in Body body2, RVector3 baseOffset, in CollideShapeResult result)
    {
        if (world.OwnerOf(body1.ID) is not Part p1 || world.OwnerOf(body2.ID) is not Part p2) return ValidateResult.AcceptAllContactsForThisBodyPair;
        var c1 = p1.Collider(result.SubShapeID1.Value);
        if (c1.ignoring is not { } list) return ValidateResult.AcceptContact;
        return Physics.Has(list, p2.Collider(result.SubShapeID2.Value)) ? ValidateResult.RejectContact : ValidateResult.AcceptContact;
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
        if (dirty.Count >= ShapesAheadFrom) MakeShapesAhead();
        for (int i = 0; i < dirty.Count; i++)
        {
            dirtySet.Remove(dirty[i]);   // a body rebuilt after it may give it back its colliders: then it's built again
            Build(dirty[i]);
        }
        dirty.Clear();
        dirtySet.Clear();
        if (premade.Count > 0)
        {
            foreach (var kv in premade) kv.Value.shape?.Dispose();   // made for a collider no body took after all
            premade.Clear();
        }
        world?.OptimizeIfNeeded();
    }

    /// <summary>How many objects to build at once before their slow shapes are made on workers first.</summary>
    const int ShapesAheadFrom = 16;
    readonly Dictionary<Collider, (Vector3 scale, Shape shape)> premade = new();
    readonly List<(Collider c, Vector3 scale, Func<Shape> work)> shapeWork = new();

    /// <summary>A scene's load (many objects at once): the slow shapes (meshes' trees, heightfields) are made side by
    /// side on workers, each from what its collider read on this thread, before the bodies are made one by one here.</summary>
    void MakeShapesAhead()
    {
        _ = World;   // Jolt must be set up before any shape is made
        shapeWork.Clear();
        foreach (var e in dirty)
        {
            if (e.destroyed || e.scene == null) continue;
            gathering.Clear();
            e.GetComponents(gathering);
            foreach (var c in gathering)
            {
                if (!c.isActiveAndEnabled || (c.custom ?? c as ICollisionShape) is not { } custom) continue;
                var scale = Vector3.Abs(c.transform.lossyScale);   // the scale Make gives it (Pose's own)
                try { if (custom.PrepareShape(scale) is { } work) shapeWork.Add((c, scale, work)); }
                catch (Exception) { }   // made again by ShapeOf, where its failure is reported
            }
        }
        gathering.Clear();
        if (shapeWork.Count < 2) { shapeWork.Clear(); return; }
        var made = new Shape[shapeWork.Count];
        Parallel.For(0, made.Length, i =>
        {
            try { made[i] = shapeWork[i].work(); }
            catch (Exception) { made[i] = null; }   // made again on this thread, where its failure is reported
        });
        for (int i = 0; i < made.Length; i++) premade[shapeWork[i].c] = (shapeWork[i].scale, made[i]);
        shapeWork.Clear();
    }

    void Remove(Entity e)
    {
        if (triggerParts.Remove(e, out var tp)) Drop(tp);
        if (!parts.Remove(e, out var p)) return;
        Drop(p);
    }

    void Drop(Part p)
    {
        // colliders it took from objects under it are theirs again (or the next body's) when it's rebuilt
        foreach (var c in p.colliders) if (c.entity != p.entity) Dirty(c.entity);
        World.DestroyBody(p.id);
        foreach (var s in p.shapes) s.Dispose();
        if (p.rb != null && p.rb.body == p) p.rb.body = null;
        if (p.motion != Motion.Static) moving.Remove(p);
    }

    void Build(Entity e)
    {
        Remove(e);
        if (e.destroyed || e.scene == null || !Runtime.Scenes.Contains(e.scene)) return;
        var rb = BodyOn(e);
        found.Clear();
        if (rb == null && OwnerOf(e) is { } owner)
        {
            // Unity's compound bodies: colliders under an object with a rigidbody are part of its body. The owner
            // rebuilds when one here is on and not in it yet, or is in it and now off.
            e.GetComponents(found);
            foreach (var c in found)
                if (c.isActiveAndEnabled != (PartOf(c) != null)) { Dirty(owner); break; }
            found.Clear();
            return;
        }
        // a body of its own now (a rigidbody given or switched on): the body above lets go of what it had from here
        if (rb != null && OwnerOf(e) is { } above && (Holds(parts, above, e) || Holds(triggerParts, above, e))) Dirty(above);
        Gather(e, e, rb != null);
        if (found.Count == 0) return;
        solids.Clear(); triggers.Clear();
        foreach (var c in found) (c.isTrigger ? triggers : solids).Add(c);
        _ = World;   // Jolt must be set up before any shape is made
        var motion = rb == null ? Motion.Static : rb.isKinematic || (rb.constraints & RigidbodyConstraints.FreezeAll) == RigidbodyConstraints.FreezeAll ? Motion.Kinematic : Motion.Dynamic;
        if (solids.Count > 0)
        {
            var p = Make(e, solids, motion, rb, trigger: false);
            if (p != null) parts[e] = p;
            if (rb != null) rb.body = p;
        }
        // triggers ride along with the object: kinematic on a body, static without one
        if (triggers.Count > 0 && Make(e, triggers, motion == Motion.Static ? Motion.Static : Motion.Kinematic, rb, trigger: true) is { } tp) triggerParts[e] = tp;
    }

    /// <summary>Whether <paramref name="owner"/>'s body has a collider of <paramref name="e"/>'s, or of an object's under it.</summary>
    static bool Holds(Dictionary<Entity, Part> table, Entity owner, Entity e)
    {
        if (!table.TryGetValue(owner, out var p)) return false;
        foreach (var c in p.colliders)
            for (var at = c.entity; at != null && at != owner; at = at.parent) if (at == e) return true;
        return false;
    }

    static Rigidbody BodyOn(Entity e) => e.GetComponent<Rigidbody>() is { isActiveAndEnabled: true } rb ? rb : null;

    /// <summary>The nearest object above <paramref name="e"/> with an enabled rigidbody: the body its colliders join.</summary>
    static Entity OwnerOf(Entity e)
    {
        for (var a = e.parent; a != null; a = a.parent) if (BodyOn(a) != null) return a;
        return null;
    }

    readonly List<Collider> gathering = new();

    /// <summary>The enabled colliders of <paramref name="e"/> and, for a body, of the objects under it down to any with a
    /// rigidbody of its own.</summary>
    void Gather(Entity root, Entity e, bool withChildren)
    {
        gathering.Clear();
        e.GetComponents(gathering);
        foreach (var c in gathering) if (c.isActiveAndEnabled) found.Add(c);
        if (!withChildren) return;
        for (int i = 0; i < e.children.Count; i++)
        {
            var child = e.children[i];
            if (child.destroyed || BodyOn(child) != null) continue;
            Gather(root, child, true);
        }
    }

    /// <summary>Where a collider's shape sits in its body: its centre (and a capsule's turn) on the body's own object,
    /// or where its object is under the body's; sizes take the collider's own object's scale.</summary>
    static (Vector3 offset, Quaternion turn, Vector3 scale) Pose(Collider c, Transform body, Vector3 bodyScale)
    {
        if (c.entity == body.entity) return (c.center * bodyScale, c.ShapeTurn, bodyScale);
        var ct = c.transform;
        var inverse = Quaternion.Inverse(body.rotation);
        var offset = Vector3.Transform(ct.TransformPoint(c.center) - body.position, inverse);
        return (offset, Quaternion.Normalize(inverse * ct.rotation * c.ShapeTurn), Vector3.Abs(ct.lossyScale));
    }

    Part Make(Entity e, List<Collider> colliders, Motion motion, Rigidbody rb, bool trigger)
    {
        var t = e.transform;
        var scale = Vector3.Abs(t.lossyScale);
        var p = new Part { entity = e, rb = rb, colliders = colliders.ToArray(), motion = motion };
        Shape shape;
        compound.Clear();
        foreach (var c in p.colliders)
        {
            if (c.ignoring != null) WatchIgnores();
            var (offset, turn, own) = Pose(c, t, scale);
            var s = ShapeOf(c, own);
            p.shapes.Add(s);
            compound.Add((s, offset, turn));
            if (p.motion == Motion.Dynamic && s.Type is ShapeType.Mesh or ShapeType.HeightField)
            {
                Log.Warn($"physics: {e.name} can't be a moving body with a hollow shape (a terrain, a mesh made in code); it stays kinematic");
                p.motion = Motion.Kinematic;
                p.rigid = true;
            }
        }
        if (compound.Count == 1)
        {
            shape = Shapes.Place(compound[0].Item1, compound[0].Item2, compound[0].Item3);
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
            Layer = Layers.Make(e.layer, trigger, p.motion != Motion.Static, rb != null && !rb.detectCollisions),
            Sensor = trigger,
            Friction = Sane.Within(first.friction, 0, 1e4f, 0.6f),
            Restitution = Sane.Within(first.bounciness, 0, 1, 0),
            GravityFactor = 1,
        };
        if (rb != null && !trigger)
        {
            d.Mass = Sane.Within(rb.mass, 1e-4f, 1e9f, 1);
            d.LinearDamping = Sane.Within(rb.drag, 0, 1e6f, 0);
            d.AngularDamping = Sane.Within(rb.angularDrag, 0, 1e6f, 0);
            d.GravityFactor = rb.useGravity ? 1 : 0;
            d.ContinuousCollision = rb.continuous;
            d.Dofs = Dofs(rb.constraints);
        }
        p.layer = e.layer;
        p.lastPos = t.position;
        p.lastRot = t.rotation;
        p.id = World.CreateBody(shape, Sane.Or(p.lastPos, Nowhere), Sane.Unit(p.lastRot), d, p);
        if (p.id.IsInvalid)
        {
            foreach (var s in p.shapes) s.Dispose();
            if (!fullSaid) Log.Error($"physics: no room for more than {World.MaxBodies} bodies; {e.name} and any after it collide with nothing");
            fullSaid = true;
            return null;
        }
        if (p.motion != Motion.Static) moving.Add(p);
        return p;
    }

    /// <summary>Where a body goes whose object is nowhere (a NaN position): out of everything's way.</summary>
    static readonly Vector3 Nowhere = new(0, -Sane.Large, 0);
    bool fullSaid;

    /// <summary>Unity's frozen axes as the ones Jolt lets move (all of them when nothing is frozen).</summary>
    static AllowedDOFs Dofs(RigidbodyConstraints c)
    {
        if (c == RigidbodyConstraints.None) return AllowedDOFs.All;
        AllowedDOFs d = 0;
        if ((c & RigidbodyConstraints.FreezePositionX) == 0) d |= AllowedDOFs.TranslationX;
        if ((c & RigidbodyConstraints.FreezePositionY) == 0) d |= AllowedDOFs.TranslationY;
        if ((c & RigidbodyConstraints.FreezePositionZ) == 0) d |= AllowedDOFs.TranslationZ;
        if ((c & RigidbodyConstraints.FreezeRotationX) == 0) d |= AllowedDOFs.RotationX;
        if ((c & RigidbodyConstraints.FreezeRotationY) == 0) d |= AllowedDOFs.RotationY;
        if ((c & RigidbodyConstraints.FreezeRotationZ) == 0) d |= AllowedDOFs.RotationZ;
        return d;
    }

    Shape ShapeOf(Collider c, Vector3 scale)
    {
        if (premade.Remove(c, out var ahead))
        {
            if (ahead.shape != null && ahead.scale == scale) return ahead.shape;
            ahead.shape?.Dispose();
        }
        if ((c.custom ?? c as ICollisionShape) is { } custom && Custom(c, custom, scale) is { } made) return made;
        var size = Vector3.Abs(c.size);
        switch (c.shape)
        {
            case ColliderShape.Sphere:
                return Shapes.Sphere(0.5f * size.X * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z)));
            case ColliderShape.Capsule:
            {
                c.CapsuleSize(scale, out float half, out float r);
                return Shapes.CapsuleY(half, r);
            }
            default:
                return Shapes.Box(0.5f * size * scale);
        }
    }

    /// <summary>A shape made in code (a terrain's, a game's own): one that throws collides with nothing.</summary>
    static Shape Custom(Collider c, ICollisionShape custom, Vector3 scale)
    {
        try { return custom.MakeShape(scale) is { } made ? Shapes.Made(made, c.entity.name) : null; }
        catch (Exception e)
        {
            Runtime.CallbackThrew(null, $"making {c.entity.name}'s collision shape", e);
            return Shapes.Sphere(Shapes.MinSize);
        }
    }

    // ---- the loop ----

    /// <summary>A script made a body kinematic or dynamic (Rigidbody.isKinematic is a plain field, as in Unity, so the
    /// change is seen here): its body is made again with the new motion. A client's copy of a horse is kinematic until
    /// its own rider takes it, for one.</summary>
    static bool MotionChanged(Part p)
    {
        if (p.rb == null || p.motion == Motion.Static || p.rigid) return false;
        bool kinematic = p.rb.isKinematic || (p.rb.constraints & RigidbodyConstraints.FreezeAll) == RigidbodyConstraints.FreezeAll;
        return kinematic != (p.motion == Motion.Kinematic);
    }

    public void FixedStep(float dt)
    {
        // a script moved an object to another layer: its body is made again in that layer
        foreach (var kv in parts) if (kv.Value.layer != kv.Key.layer || MotionChanged(kv.Value)) Dirty(kv.Key);
        foreach (var kv in triggerParts) if (kv.Value.layer != kv.Key.layer) Dirty(kv.Key);
        Sync();
        if (world == null || parts.Count + triggerParts.Count == 0) return;
        var bi = world.Bodies;
        for (int i = 0; i < moving.Count; i++)
        {
            var p = moving[i];
            var t = p.entity.transform;
            var pos = t.position; var rot = t.rotation;
            if (!Sane.Fine(pos) || !Sane.Fine(rot))
            {
                // nowhere: the body stays where it is, and a dynamic one brings its object back there after the step
                if (p.motion == Motion.Dynamic) bi.ActivateBody(p.id);
                continue;
            }
            rot = Sane.Unit(rot);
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
            Vector3 pos = bi.GetPosition(p.id); var rot = bi.GetRotation(p.id);
            if (!Sane.Fine(pos) || !Sane.Fine(rot))
            {
                // the step threw it out of the world: back where it last was, still
                bi.SetPositionAndRotation(p.id, pos = Sane.Or(p.lastPos, Nowhere), rot = Sane.Unit(p.lastRot), Activation.Activate);
                bi.SetLinearVelocity(p.id, Vector3.Zero);
                bi.SetAngularVelocity(p.id, Vector3.Zero);
            }
            t.position = pos;
            t.rotation = rot;
            p.lastPos = t.position; p.lastRot = t.rotation;
        }
    }

    /// <summary>The body above lets go of the colliders it had from an object that leaves it.</summary>
    public void Reparenting(Entity e)
    {
        if (world != null && OwnerOf(e) is { } above && (Holds(parts, above, e) || Holds(triggerParts, above, e))) Dirty(above);
    }

    public void FieldWritten(Behaviour b, string field)
    {
        if (b is not Transform t || world == null) return;
        Moved(t.entity, field == "localScale" || field == "parent");
        if (OwnerOf(t.entity) is { } owner) Dirty(owner);   // a collider under a body moved within it
    }

    /// <summary>A command moved an object: its static bodies (and its children's) follow; a new scale rebuilds them.</summary>
    void Moved(Entity e, bool rebuild)
    {
        if (parts.TryGetValue(e, out var p)) Moved(e, p, rebuild);
        if (triggerParts.TryGetValue(e, out var tp)) Moved(e, tp, rebuild);
        for (int i = 0; i < e.children.Count; i++) Moved(e.children[i], rebuild);
    }

    void Moved(Entity e, Part p, bool rebuild)
    {
        if (rebuild) Dirty(e);
        else if (p.motion == Motion.Static)
        {
            p.lastPos = e.transform.position; p.lastRot = e.transform.rotation;
            world.Bodies.SetPositionAndRotation(p.id, Sane.Or(p.lastPos, Nowhere), Sane.Unit(p.lastRot), Activation.DontActivate);
        }
    }

    public void SceneUnloaded(LiveScene scene) { Sync(); world?.ForgetHits(); }

    public void Dispose()
    {
        if (Current == this) Current = null;
        if (world == null) return;
        foreach (var p in parts.Values)
        {
            foreach (var s in p.shapes) s.Dispose();
            if (p.rb != null && p.rb.body == p) p.rb.body = null;   // its body goes with the world
        }
        foreach (var p in triggerParts.Values) foreach (var s in p.shapes) s.Dispose();
        parts.Clear(); triggerParts.Clear(); moving.Clear();
        world.Dispose();
        world = null;
    }
}
