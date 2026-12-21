using System.Numerics;

namespace Kettle;

/// <summary>
/// Unity's Object: what objects, behaviours and assets (data made in code, textures, meshes, materials) have in
/// common — a name, the editor's flags, an instance ID, a truth test that is false once it's destroyed
/// (<c>if (target)</c>), and the statics a game calls on it: <see cref="Destroy(object)"/>, <see cref="Instantiate{T}(T)"/>
/// and the searches. Unity's <c>== null</c> on a destroyed object isn't copied: compare with <c>!target</c> or
/// <see cref="Entity.destroyed"/>.
/// </summary>
public abstract class Object
{
    string objectName = "";
    int instanceId;
    static int nextInstanceId;

    public virtual string name { get => objectName; set => objectName = value ?? ""; }
    /// <summary>The project file it was loaded from (an asset named in a field), else null: what a field saves.</summary>
    internal string assetPath;
    /// <summary>Unity's editor and save flags: kept, and nothing reads them yet.</summary>
    public HideFlags hideFlags { get; set; }

    /// <summary>A number that is this object's alone for the life of the process.</summary>
    public int GetInstanceID()
    {
        if (instanceId == 0) instanceId = Interlocked.Increment(ref nextInstanceId);
        return instanceId;
    }

    /// <summary>Destroyed (an object, behaviour, or data that was destroyed).</summary>
    internal virtual bool gone => false;

    /// <summary>Unity's <c>if (thing)</c>: there, and not destroyed.</summary>
    public static implicit operator bool(Object o) => o is not null && !o.gone;

    public override string ToString() => $"{name} ({GetType().Name})";

    /// <summary>A copy of this asset for <see cref="Instantiate{T}(T)"/>: its fields copied (types that hold arrays they
    /// change in place copy those too).</summary>
    protected internal virtual Object Copy() => (Object)MemberwiseClone();

    // ---- destroying ----

    /// <summary>Unity's Destroy: an object (with its children), a behaviour, or data made in code. Usable where there's
    /// no scene at hand, as Unity's static is.</summary>
    public static void Destroy(object thing)
    {
        switch (thing)
        {
            case Entity e: e.scene?.Destroy(e); break;
            case Behaviour b: b.entity?.scene?.Destroy(b); break;
            case ScriptableObject s: s.Destroy(); break;
            case Texture2D t: t.Destroy(); break;
        }
    }

    /// <summary>Destroys after <paramref name="t"/> seconds of game time (at once if t ≤ 0).</summary>
    public static void Destroy(object thing, float t)
    {
        if (t <= 0) { Destroy(thing); return; }
        var scene = thing switch { Entity e => e.scene, Behaviour b => b.entity?.scene, _ => null };
        if (scene == null) Destroy(thing);
        else scene.DestroyLater(thing, t);
    }

    public static void DestroyImmediate(object thing) => Destroy(thing);
    public static void DestroyImmediate(object thing, bool allowDestroyingAssets) => Destroy(thing);

    /// <summary>Keeps the object (its whole top-level object) when another scene loads: it moves to the runtime's
    /// persistent scene (<see cref="Runtime.PersistentScene"/>) at the next point between phases.</summary>
    public static void DontDestroyOnLoad(object target)
    {
        var e = target switch { Entity x => x, Behaviour b => b.entity, _ => null };
        e?.scene?.runtime.Keep(e);
    }

    // ---- copying (Unity's Instantiate) ----

    /// <summary>A copy of <paramref name="original"/>: an object with its children and behaviours (fields copied,
    /// references inside it pointing into the copy, then Awake and OnEnable), named "… (Clone)", in the original's
    /// scene; for a behaviour, the copy of its whole object, returning the matching behaviour; for an asset, a copy of
    /// it.</summary>
    public static T Instantiate<T>(T original) where T : Object => (T)Copy(original, null, false, null, default);
    public static T Instantiate<T>(T original, Transform parent) where T : Object => (T)Copy(original, parent, false, null, default);
    public static T Instantiate<T>(T original, Transform parent, bool instantiateInWorldSpace) where T : Object
        => (T)Copy(original, parent, instantiateInWorldSpace, null, default);
    public static T Instantiate<T>(T original, Vector3 position, Quaternion rotation) where T : Object
        => (T)Copy(original, null, false, position, rotation);
    public static T Instantiate<T>(T original, Vector3 position, Quaternion rotation, Transform parent) where T : Object
        => (T)Copy(original, parent, false, position, rotation);

    static Object Copy(Object original, Transform parent, bool worldStays, Vector3? position, Quaternion rotation)
    {
        ArgumentNullException.ThrowIfNull(original, "original");
        var source = original switch { Entity e => e, Behaviour b => b.entity, _ => null };
        if (source == null)
        {
            var copy = original.Copy();
            copy.instanceId = 0;
            copy.name = original.name + "(Clone)";
            if (copy is ScriptableObject s) s.Created();
            return copy;
        }
        // a prefab's template is copied into the active scene, as Unity's Instantiate puts a prefab's copy there
        var scene = parent?.scene ?? (source.scene is { holdsPrefabs: false } own ? own : null) ?? SceneManager.GetActiveScene()
            ?? throw new InvalidOperationException($"Instantiate({source.name}): no scene is loaded");
        var made = scene.Clone(source, parent?.entity, worldStays, position, rotation);
        if (original is not Behaviour wanted) return made;
        // the behaviour at the same place in the copy
        int index = source.components.IndexOf(wanted);
        if (index >= 0 && index < made.components.Count && made.components[index].GetType() == wanted.GetType()) return made.components[index];
        foreach (var c in made.components) if (c.GetType() == wanted.GetType()) return c;
        return null;
    }

    // ---- Unity's static searches (see Finding) ----

    public static T FindFirstObjectByType<T>() where T : class => Finding.First<T>();
    public static T FindFirstObjectByType<T>(FindObjectsInactive inactive) where T : class => Finding.First<T>(inactive == FindObjectsInactive.Include);
    public static T FindAnyObjectByType<T>() where T : class => Finding.First<T>();
    public static T FindAnyObjectByType<T>(FindObjectsInactive inactive) where T : class => Finding.First<T>(inactive == FindObjectsInactive.Include);
    public static T FindObjectOfType<T>() where T : class => Finding.First<T>();
    public static T FindObjectOfType<T>(bool includeInactive) where T : class => Finding.First<T>(includeInactive);
    public static T[] FindObjectsByType<T>(FindObjectsSortMode sortMode) where T : class => Finding.All<T>();
    public static T[] FindObjectsByType<T>(FindObjectsInactive inactive, FindObjectsSortMode sortMode) where T : class => Finding.All<T>(inactive == FindObjectsInactive.Include);
    public static T[] FindObjectsOfType<T>() where T : class => Finding.All<T>();
    public static T[] FindObjectsOfType<T>(bool includeInactive) where T : class => Finding.All<T>(includeInactive);
}
