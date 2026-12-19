namespace Kettle;

/// <summary>How Unity's FindObjectsByType orders what it finds; Kettle always gives scene order (roots, then depth
/// first), which is stable from run to run.</summary>
public enum FindObjectsSortMode { None, InstanceID }

/// <summary>Whether FindObjectsByType looks into switched-off objects.</summary>
public enum FindObjectsInactive { Exclude, Include }

/// <summary>Unity's static object searches over every scene of the running game (<see cref="Runtime.Current"/>), in
/// scene order. They walk every object, so as in Unity they're for start-up, not every frame.</summary>
public static class Finding
{
    public static T First<T>(bool includeInactive = false) where T : class
    {
        var r = Runtime.Current;
        if (r == null) return null;
        foreach (var s in r.Scenes)
            foreach (var root in s.roots)
                if (Walk<T>(root, includeInactive, null) is { } found) return found;
        return null;
    }

    public static T[] All<T>(bool includeInactive = false) where T : class
    {
        var list = new List<T>();
        var r = Runtime.Current;
        if (r != null)
            foreach (var s in r.Scenes)
                foreach (var root in s.roots) Walk(root, includeInactive, list);
        return list.ToArray();
    }

    static T Walk<T>(Entity e, bool includeInactive, List<T> into) where T : class
    {
        if (!includeInactive && !e.activeSelf) return null;
        if (e is T self) { if (into == null) return self; into.Add(self); }
        foreach (var c in e.components)
            if (!c.isDestroyed && c is T t) { if (into == null) return t; into.Add(t); }
        foreach (var child in e.children)
            if (Walk(child, includeInactive, into) is { } found) return found;
        return null;
    }
}
