using System.Numerics;

namespace Kettle.Shells;

/// <summary>Where objects are by their saved data: each Transform's localPosition, localRotation (Euler degrees) and
/// localScale, composed up the parent chain. Shells draw and pick from this, not from the running game.</summary>
public static class Placement
{
    public static Matrix4x4 Local(ObjectData o)
    {
        var t = o.GetComponent("Transform");
        Vector3 p = Vector3.Zero, r = Vector3.Zero, s = Vector3.One;
        t?.Get("localPosition")?.TryVector3(out p);
        t?.Get("localRotation")?.TryVector3(out r);
        if (t?.Get("localScale") is { } sv) sv.TryVector3(out s);
        return Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(Euler.ToQuaternion(r)) * Matrix4x4.CreateTranslation(p);
    }

    /// <summary>The object's saved local-to-world matrix.</summary>
    public static Matrix4x4 World(SceneData scene, ObjectId id)
    {
        var m = Matrix4x4.Identity;
        for (var o = scene.Get(id); o != null; o = o.Parent.IsNone ? null : scene.Get(o.Parent)) m *= Local(o);
        return m;
    }

    /// <summary>The parent's local-to-world matrix (identity at the root).</summary>
    public static Matrix4x4 ParentWorld(SceneData scene, ObjectId id)
    {
        var o = scene.Get(id);
        return o == null || o.Parent.IsNone ? Matrix4x4.Identity : World(scene, o.Parent);
    }

    public static Vector3 LocalPosition(ObjectData o)
    {
        Vector3 p = Vector3.Zero;
        o.GetComponent("Transform")?.Get("localPosition")?.TryVector3(out p);
        return p;
    }

    /// <summary>The object's saved scale in the world (largest axis), for picking and outlines.</summary>
    public static float Size(SceneData scene, ObjectId id)
    {
        var m = World(scene, id);
        return MathF.Max(new Vector3(m.M11, m.M12, m.M13).Length(), MathF.Max(new Vector3(m.M21, m.M22, m.M23).Length(), new Vector3(m.M31, m.M32, m.M33).Length()));
    }
}
