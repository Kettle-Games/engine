using System.Numerics;
using JoltPhysicsSharp;


namespace Kettle.Physics;

public static partial class Physics
{
    /// <summary>
    /// Whether collider <paramref name="colliderA"/>, posed at (<paramref name="positionA"/>, <paramref name="rotationA"/>),
    /// overlaps <paramref name="colliderB"/> posed at (<paramref name="positionB"/>, <paramref name="rotationB"/>); if so,
    /// the direction and distance that move A out by the least (Unity's ComputePenetration). Triggers and layers
    /// don't matter. B must be enabled (in a body); A need not be.
    /// </summary>
    public static bool ComputePenetration(Collider colliderA, Vector3 positionA, Quaternion rotationA,
        Collider colliderB, Vector3 positionB, Quaternion rotationB, out Vector3 direction, out float distance)
    {
        direction = Vector3.Zero;
        distance = 0;
        var s = PhysicsSystem.Current;
        if (s == null || colliderA == null || colliderB == null) return false;
        if (!Sane.Fine(positionA) || !Sane.Fine(positionB)) return false;
        rotationA = Sane.Unit(rotationA); rotationB = Sane.Unit(rotationB);
        s.Sync();
        var part = s.PartOf(colliderB);
        if (part == null) return false;
        var shape = s.QueryShapeOf(colliderA, out var offset, out bool owned);
        try
        {
            // A in the world, then moved by however B's body sits apart from where the caller posed B
            var a = Matrix4x4.CreateFromQuaternion(rotationA) * Matrix4x4.CreateTranslation(positionA + Vector3.Transform(offset, rotationA));
            var t = colliderB.transform;
            var given = Matrix4x4.CreateFromQuaternion(rotationB) * Matrix4x4.CreateTranslation(positionB);
            var actual = Matrix4x4.CreateFromQuaternion(t.rotation) * Matrix4x4.CreateTranslation(t.position);
            var back = Matrix4x4.Identity;
            bool moved = given != actual;
            if (moved && Matrix4x4.Invert(given, out var givenInverse))
            {
                var toActual = givenInverse * actual;
                a *= toActual;
                Matrix4x4.Invert(toActual, out back);
            }
            s.Only.Part = part;
            s.Only.Collider = colliderB;
            int n = s.World.CollideShape(shape, Vector3.One, a, Collect.Closest, hitTriggers: true, s.Only, allLayers: true);
            s.Only.Part = null; s.Only.Collider = null;
            if (n == 0 || s.World.Hits[0].Depth <= 0) return false;
            ref var h = ref s.World.Hits[0];
            direction = moved ? Vector3.Normalize(Vector3.TransformNormal(h.Normal, back)) : h.Normal;
            distance = h.Depth;
            return true;
        }
        finally { if (owned) shape.Dispose(); }
    }

    /// <summary>Makes two colliders pass through each other (or collide again), as Unity's IgnoreCollision. Holds
    /// while both exist; queries still see both.</summary>
    public static void IgnoreCollision(Collider collider1, Collider collider2, bool ignore = true)
    {
        if (collider1 == null || collider2 == null || ReferenceEquals(collider1, collider2)) return;
        Set(collider1, collider2, ignore);
        Set(collider2, collider1, ignore);
        if (ignore) PhysicsSystem.Current?.WatchIgnores();
    }

    public static bool GetIgnoreCollision(Collider collider1, Collider collider2) => collider1?.ignoring is { } l && Has(l, collider2);

    static void Set(Collider c, Collider other, bool ignore)
    {
        if (ignore) { if (!(c.ignoring is { } l && Has(l, other))) (c.ignoring ??= new()).Add(other); }
        else if (c.ignoring is { } l)
            for (int i = l.Count - 1; i >= 0; i--) if (ReferenceEquals(l[i], other)) l.RemoveAt(i);
    }

    internal static bool Has(List<Collider> list, Collider c)
    {
        for (int i = 0; i < list.Count; i++) if (ReferenceEquals(list[i], c)) return true;
        return false;
    }
}
