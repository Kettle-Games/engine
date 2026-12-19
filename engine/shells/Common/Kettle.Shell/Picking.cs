using Kettle.Kernel;

namespace Kettle.Shells;

/// <summary>
/// What a click in a scene view selects, the same in both shells (Unity's rule). The view finds the deepest object
/// under the pointer; a click selects the outermost "unit" holding it: a placed prefab's root, else the object right
/// under a scene section (a root that only groups, such as World), else the root itself. Clicking again where the
/// selection already holds the hit goes one level deeper toward it (and from the hit back out to the unit), and
/// Alt-click picks the deepest object directly.
/// </summary>
public static class Picking
{
    /// <summary>The key a placed prefab's root carries, naming the prefab file (when the data says so).</summary>
    public const string PrefabKey = "prefab";

    // the hit's line of parents, outermost first (clicks only, so one list reused)
    static readonly List<ObjectId> chain = new();

    /// <summary>What a click on <paramref name="hit"/> selects, given what is selected now.</summary>
    public static ObjectId Choose(SceneData scene, ObjectId hit, IReadOnlyList<ObjectId> selected, bool deepest = false)
    {
        if (hit.IsNone || deepest || scene == null || !scene.Contains(hit)) return hit;
        int unit = Chain(scene, hit);
        if (selected != null && selected.Count == 1)
        {
            int at = chain.IndexOf(selected[0]);
            if (at >= unit) return at + 1 < chain.Count ? chain[at + 1] : chain[unit];
        }
        return chain[unit];
    }

    /// <summary>The unit a click on <paramref name="hit"/> selects first.</summary>
    public static ObjectId Unit(SceneData scene, ObjectId hit)
    {
        if (hit.IsNone || scene == null || !scene.Contains(hit)) return hit;
        return chain[Chain(scene, hit)];
    }

    /// <summary>Whether <paramref name="selected"/> is the hit's unit or lies between it and the hit (a click there
    /// steps deeper rather than starting over).</summary>
    public static bool Holds(SceneData scene, ObjectId selected, ObjectId hit)
    {
        if (hit.IsNone || selected.IsNone || scene == null || !scene.Contains(hit)) return false;
        int unit = Chain(scene, hit);
        return chain.IndexOf(selected) >= unit;
    }

    /// <summary>Fills <see cref="chain"/> from the root to <paramref name="hit"/>; returns the unit's index in it.</summary>
    static int Chain(SceneData scene, ObjectId hit)
    {
        chain.Clear();
        for (var o = scene.Get(hit); o != null; o = o.Parent.IsNone ? null : scene.Get(o.Parent)) chain.Add(o.Id);
        chain.Reverse();
        for (int i = 0; i < chain.Count; i++) if (IsPrefabRoot(scene.Get(chain[i]))) return i;
        return chain.Count > 1 && IsSection(scene.Get(chain[0])) ? 1 : 0;
    }

    static bool IsPrefabRoot(ObjectData o)
    {
        foreach (var kv in o.Extra) if (kv.Key == PrefabKey) return true;
        return false;
    }

    /// <summary>A root that only groups: children, and nothing but its Transform.</summary>
    public static bool IsSection(ObjectData o)
    {
        if (o == null || !o.Parent.IsNone || o.Children.Count == 0) return false;
        foreach (var c in o.Components) if (c.Type != "Transform") return false;
        return true;
    }
}
