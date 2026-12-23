namespace Kettle;

/// <summary>A live object: an ID, a name, a place in the hierarchy, a transform and its behaviours.</summary>
public sealed class Entity : Object
{
    public readonly ObjectId id;
    public Entity parent { get; internal set; }
    public readonly List<Entity> children = new();
    public readonly List<Behaviour> components = new();
    public Transform transform { get; internal set; }
    public LiveScene scene { get; internal set; }
    public bool destroyed { get; internal set; }
    /// <summary>Being destroyed: its scripts' OnDisable and OnDestroy run now.</summary>
    internal bool destroying;
    internal override bool gone => destroyed;
    /// <summary>Made by a script, not built from saved data (never saved).</summary>
    public bool spawned { get; internal set; }
    /// <summary>When a script made it: play time in seconds (<c>Time.time</c> then).</summary>
    public double spawnedAt { get; internal set; }
    /// <summary>The script whose code made it (its object is <c>spawnedBy.entity</c>), or null when no script's code was
    /// running (the editor, the network module, physics callbacks).</summary>
    public Behaviour spawnedBy { get; internal set; }

    internal Entity(ObjectId id, string name) { this.id = id; this.name = name; }

    /// <summary>Unity's <c>new GameObject(name, typeof(A), …)</c>: a script's object in the running game's active scene
    /// (<see cref="SceneManager.GetActiveScene"/>); a behaviour usually says <c>scene.Spawn(name)</c> to choose its own.</summary>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "the game's behaviour types are rooted in the player build")]
    public Entity(string name = "New Game Object", params Type[] components) : this(ObjectId.New(), name)
    {
        var s = SceneManager.GetActiveScene() ?? throw new InvalidOperationException($"new Entity(\"{name}\"): no scene is loaded");
        s.Join(this);
        foreach (var t in components) AddComponent(t);
    }

    public T GetComponent<T>() where T : Behaviour
    {
        for (int i = 0; i < components.Count; i++) if (components[i] is T t && !t.destroyed) return t;
        return null;
    }

    public bool TryGetComponent<T>(out T component) where T : Behaviour => (component = GetComponent<T>()) != null;

    public Behaviour GetComponent(ObjectId componentId)
    {
        for (int i = 0; i < components.Count; i++) if (components[i].componentId == componentId) return components[i];
        return null;
    }

    public void GetComponents<T>(List<T> into) where T : Behaviour
    {
        into.Clear();   // as Unity's: the list holds this call's results only
        AddComponents(into);
    }

    void AddComponents<T>(List<T> into) where T : Behaviour
    {
        for (int i = 0; i < components.Count; i++) if (components[i] is T t && !t.destroyed) into.Add(t);
    }

    /// <summary>The first <typeparamref name="T"/> on this entity or the nearest ancestor that has one (Unity's meaning).</summary>
    public T GetComponentInParent<T>() where T : Behaviour
    {
        for (var e = this; e != null; e = e.parent) { var t = e.GetComponent<T>(); if (t != null) return t; }
        return null;
    }

    /// <summary>The first <typeparamref name="T"/> on this entity or below it, depth first (Unity's meaning).</summary>
    public T GetComponentInChildren<T>() where T : Behaviour
    {
        var t = GetComponent<T>();
        if (t != null) return t;
        for (int i = 0; i < children.Count; i++) { t = children[i].GetComponentInChildren<T>(); if (t != null) return t; }
        return null;
    }

    /// <summary>Unity's includeInactive forms: Kettle has no inactive entities, so the flag changes nothing.</summary>
    public T GetComponentInChildren<T>(bool includeInactive) where T : Behaviour => GetComponentInChildren<T>();
    public T GetComponentInParent<T>(bool includeInactive) where T : Behaviour => GetComponentInParent<T>();
    public T[] GetComponentsInChildren<T>(bool includeInactive) where T : Behaviour => GetComponentsInChildren<T>();
    public void GetComponentsInChildren<T>(bool includeInactive, List<T> into) where T : Behaviour => GetComponentsInChildren(into);

    /// <summary>Every <typeparamref name="T"/> on this entity and below it, depth first, into <paramref name="into"/> (cleared first, as Unity's).</summary>
    public void GetComponentsInChildren<T>(List<T> into) where T : Behaviour
    {
        into.Clear();
        AddInChildren(into);
    }

    void AddInChildren<T>(List<T> into) where T : Behaviour
    {
        AddComponents(into);
        for (int i = 0; i < children.Count; i++) children[i].AddInChildren(into);
    }

    /// <summary>Every <typeparamref name="T"/> on this entity and its ancestors, nearest first.</summary>
    public void GetComponentsInParent<T>(List<T> into) where T : Behaviour
    {
        into.Clear();
        for (var e = this; e != null; e = e.parent) e.AddComponents(into);
    }

    /// <summary>Unity's array forms; each call makes a new array, so keep them out of per-frame code.</summary>
    public T[] GetComponents<T>() where T : Behaviour { var l = new List<T>(); GetComponents(l); return l.ToArray(); }
    public T[] GetComponentsInChildren<T>() where T : Behaviour { var l = new List<T>(); GetComponentsInChildren(l); return l.ToArray(); }
    public T[] GetComponentsInParent<T>() where T : Behaviour { var l = new List<T>(); GetComponentsInParent(l); return l.ToArray(); }

    /// <summary>Adds a live-only component (a script's; never saved), after what it requires.</summary>
    public T AddComponent<T>() where T : Behaviour, new()
    {
        AddRequired(typeof(T), 0);
        return (T)scene.AddBehaviour(this, new T(), ObjectId.New(), null, null);
    }

    // Unity's [RequireComponent], as AddComponent honours it: each behaviour a type needs (and isn't here yet) is added
    // first, so a UI graphic's RectTransform has taken the Transform's place by the time the graphic is there
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "a required type is a registered one (made by its ComponentType) or the game's, rooted in the player build")]
    void AddRequired(Type type, int depth)
    {
        if (depth > 8) return;
        foreach (var attribute in type.GetCustomAttributes(typeof(RequireComponentAttribute), inherit: true))
        {
            var need = (RequireComponentAttribute)attribute;
            Require(need.m_Type0, depth); Require(need.m_Type1, depth); Require(need.m_Type2, depth);
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "as AddRequired")]
    void Require(Type t, int depth)
    {
        if (t == null || t.IsAbstract || !typeof(Behaviour).IsAssignableFrom(t) || t.IsInstanceOfType(transform)) return;
        for (int i = 0; i < components.Count; i++) if (t.IsInstanceOfType(components[i]) && !components[i].destroyed) return;
        AddRequired(t, depth + 1);
        var made = scene.runtime.Types.Of(t)?.Create() ?? (Behaviour)Activator.CreateInstance(t)!;
        scene.AddBehaviour(this, made, ObjectId.New(), null, null);
    }

    /// <summary>Unity's untyped form: <paramref name="type"/> must be a behaviour with a parameterless constructor. A
    /// Transform is already there, so asking for one gives it back; a RectTransform takes its place.</summary>
    public Behaviour AddComponent([System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type type)
    {
        if (type.IsInstanceOfType(transform)) return transform;
        if (!typeof(Behaviour).IsAssignableFrom(type) || type.IsAbstract)
            throw new ArgumentException($"{type.Name} isn't a behaviour that can be added", nameof(type));
        AddRequired(type, 0);
        return scene.AddBehaviour(this, (Behaviour)Activator.CreateInstance(type)!, ObjectId.New(), null, null);
    }

    public string path => parent == null ? name : parent.path + "/" + name;

    internal bool selfActive = true, hierarchyActive = true;

    /// <summary>Switched on itself (Unity's activeSelf), whatever its parents are.</summary>

    internal int layerValue;
    /// <summary>Unity's layer, 0 to 31: physics queries take a mask of layers, and which layers collide is set per pair.
    /// Saved on the object (<see cref="ObjectData.Layer"/>); a script's change is live only.</summary>
    public int layer { get => layerValue; set => layerValue = value & 31; }
    /// <summary>Unity's static flag: marks an object that never moves. Kept for scripts; Kettle doesn't batch by it.</summary>
    public bool isStatic { get; set; }
    public bool activeSelf => selfActive;
    /// <summary>Switched on, and so are all its parents: its behaviours run and it's drawn.</summary>
    public bool activeInHierarchy => hierarchyActive;

    /// <summary>Switches the object on or off, with its children: behaviours get OnEnable/OnDisable (and Awake the
    /// first time), and it's drawn only while on. A live change, as Unity's is at run time; it isn't saved.</summary>
    public void SetActive(bool value)
    {
        if (selfActive == value) return;
        selfActive = value;
        scene?.ActiveChanged(this);
    }

    public override string ToString() => name;
}
