namespace Kettle;

/// <summary>A live object: an ID, a name, a place in the hierarchy, a transform and its behaviours.</summary>
public sealed class Entity
{
    public readonly ObjectId id;
    public string name;
    public Entity parent { get; internal set; }
    public readonly List<Entity> children = new();
    public readonly List<Behaviour> components = new();
    public Transform transform { get; internal set; }
    public LiveScene scene { get; internal set; }
    public bool destroyed { get; internal set; }
    /// <summary>Made by a script, not built from saved data (never saved).</summary>
    public bool spawned { get; internal set; }

    internal Entity(ObjectId id, string name) { this.id = id; this.name = name; }

    public T GetComponent<T>() where T : Behaviour
    {
        for (int i = 0; i < components.Count; i++) if (components[i] is T t && !t.destroyed) return t;
        return null;
    }

    public Behaviour GetComponent(ObjectId componentId)
    {
        for (int i = 0; i < components.Count; i++) if (components[i].componentId == componentId) return components[i];
        return null;
    }

    public void GetComponents<T>(List<T> into) where T : Behaviour
    {
        for (int i = 0; i < components.Count; i++) if (components[i] is T t && !t.destroyed) into.Add(t);
    }

    /// <summary>Adds a live-only component (a script's; never saved).</summary>
    public T AddComponent<T>() where T : Behaviour, new() => (T)scene.AddBehaviour(this, new T(), ObjectId.New(), null, null);

    public string path => parent == null ? name : parent.path + "/" + name;

    public override string ToString() => name;
}
