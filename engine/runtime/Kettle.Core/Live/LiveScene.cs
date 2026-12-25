namespace Kettle;

enum Phase { Awake, OnEnable, Start, FixedUpdate, Update, LateUpdate, OnDisable, OnDestroy, OnFieldChanged }

/// <summary>
/// A running scene, built from saved data and then changed only by scripts (live) or by the live bridge (commands).
/// It knows nothing about "saved": dumping it never writes a file, and nothing a script does reaches the saved data.
/// Phases run in [Order], then scene order; nothing here allocates per frame.
/// </summary>
public sealed partial class LiveScene
{
    public readonly Runtime runtime;
    public readonly string path;
    public string name;
    public readonly SceneRandom random;
    public readonly List<Entity> roots = new();
    readonly Dictionary<ObjectId, Entity> entities = new();

    readonly List<Behaviour> behaviours = new();   // sorted by (order, seq)
    readonly List<Behaviour> added = new();        // made during a phase; joins at the end of it
    readonly List<Behaviour> toStart = new();
    int destroyedCount;
    long nextSeq;
    bool inPhase;

    internal LiveScene(Runtime runtime, string path, string name, ulong seed)
    {
        this.runtime = runtime; this.path = path; this.name = name;
        random = new SceneRandom(seed);
    }

    public int Count => entities.Count;
    internal int BehaviourCount => behaviours.Count;
    internal int CoroutineCount => coroutines.Count;
    internal int DestroyLaterCount => destroyLater.Count;
    public IEnumerable<Entity> Entities => entities.Values;
    /// <summary>The top-level entities, in order (Unity's GetRootGameObjects).</summary>
    public Entity[] GetRootGameObjects() => roots.ToArray();
    /// <summary>Fills <paramref name="into"/> with the top-level entities (no allocation once it's big enough).</summary>
    public void GetRootGameObjects(List<Entity> into) { into.Clear(); into.AddRange(roots); }
    public int rootCount => roots.Count;
    public Entity Find(ObjectId id) => entities.TryGetValue(id, out var e) ? e : null;

    public Entity Find(string path)
    {
        Entity at = null;
        foreach (var part in path.Split('/'))
        {
            var list = at == null ? roots : at.children;
            at = null;
            foreach (var e in list) if (e.name == part) { at = e; break; }
            if (at == null) return null;
        }
        return at;
    }

    // ---- building from saved data ----

    /// <summary>Builds every object of <paramref name="data"/>, then runs Awake and OnEnable; Start runs at the next
    /// frame.</summary>
    static readonly Kettle.Platform.Zone makeZone = Kettle.Platform.Profiler.Zone("scene objects made"), savedZone = Kettle.Platform.Profiler.Zone("scene saved fields"),
        awakeZone = Kettle.Platform.Profiler.Zone("scene Awake"), enableZone = Kettle.Platform.Profiler.Zone("scene OnEnable");

    internal void Build(SceneData data)
    {
        var made = new List<(Entity, ObjectData)>(data.Count);
        using (makeZone.Begin()) foreach (var o in data.DepthFirst()) made.Add((Make(o), o));
        Finish(made);
    }

    internal Entity Make(ObjectData o, int index = -1)
    {
        var parent = o.Parent.IsNone ? null : Find(o.Parent);
        var e = new Entity(o.Id, o.Name) { scene = this, selfActive = o.Active, layerValue = o.Layer };
        entities[o.Id] = e;
        Attach(e, parent, index);
        foreach (var c in o.Components) MakeComponent(e, c);
        if (e.transform == null) AddBehaviour(e, new Transform(), ObjectId.New(), null, null, lifecycle: false);
        return e;
    }

    internal Behaviour MakeComponent(Entity e, ComponentData c)
    {
        var type = runtime.Types.Get(c.Type);
        Behaviour b;
        if (type == null) b = new DataComponent { typeName = c.Type ?? "" };
        else if ((b = runtime.TryCreate(type)) == null) { b = new DataComponent { typeName = c.Type }; type = null; }   // its values are kept
        b.type = type;
        return AddBehaviour(e, b, c.Id, c.Name, null, lifecycle: false);
    }

    /// <summary>Sets saved fields (after every object exists, so references resolve), then Awake and OnEnable.</summary>
    internal void Finish(List<(Entity e, ObjectData o)> made)
    {
        using (savedZone.Begin())
            foreach (var (e, o) in made)
                foreach (var c in o.Components) { var b = e.GetComponent(c.Id); if (b != null) ApplySaved(b, c); }
        // objects switched off get Awake when they're first switched on, as in Unity
        using (awakeZone.Begin())
            foreach (var (e, _) in made) if (e.hierarchyActive) for (int i = 0; i < e.components.Count; i++) Call(e.components[i], Phase.Awake);
        using (enableZone.Begin())
            foreach (var (e, _) in made) if (e.hierarchyActive) for (int i = 0; i < e.components.Count; i++) { var b = e.components[i]; if (b.enabled && !b.faulted && !b.destroyed) Call(b, Phase.OnEnable); }
    }

    /// <summary>A component saved switched off (Unity's unticked component) has <c>"enabled": false</c> among its
    /// fields; absent, it's on.</summary>
    public const string EnabledKey = "enabled";

    /// <summary>Every saved field onto the live behaviour (fields the file doesn't mention keep the code's default).</summary>
    internal void ApplySaved(Behaviour b, ComponentData c)
    {
        if (b is DataComponent d) { d.fields.Clear(); d.fields.AddRange(c.Fields); return; }
        foreach (var f in c.Fields)
        {
            var binding = b.type.Field(f.Key);
            if (binding == null && f.Key == EnabledKey) { b.enabled = f.Value.Kind != ValueKind.Bool || f.Value.AsBool; continue; }
            if (binding == null) { runtime.Warn(Unbound(b, f.Key)); continue; }
            try { binding.Set(b, f.Value, b.type.Default(f.Key)); }
            catch (Exception ex) when (ex is FormatException or ArgumentException) { runtime.Warn($"{b}: {ex.Message}"); }
        }
    }

    /// <summary>Why a saved field went nowhere. A game script with no such field at all has a value left from an older
    /// version of it (renamed, moved, or dropped in the port): Unity keeps and ignores those too, so it's said once for
    /// the script, not for every object. Otherwise the field exists but can't be set, or an engine type lacks it.</summary>
    static string Unbound(Behaviour b, string field)
    {
        var type = b.GetType();
        bool gameScript = type.Assembly.GetName().Name is { } name && !name.StartsWith("Kettle", StringComparison.Ordinal);
        if (gameScript && !Declares(type, field))
            return $"{type.Name}: saved \"{field}\" isn't a field of the script (an older version's, or dropped in the port; Unity ignores such values too)";
        return $"{b}: no public field \"{field}\" (saved value kept, not used)";
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "component types are kept whole (their fields are read and written by name)")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "component types are kept whole")]
    static bool Declares(Type type, string field)
    {
        const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
        for (var t = type; t != null && t != typeof(Behaviour); t = t.BaseType)
            if (t.GetField(field, all) != null) return true;
        return false;
    }

    internal Behaviour AddBehaviour(Entity e, Behaviour b, ObjectId id, string componentName, ComponentData data, bool lifecycle = true)
    {
        if (b is Transform replacement && e.transform != null && e.transform != replacement)
            return e.transform.GetType() == b.GetType() ? e.transform : ReplaceTransform(e, replacement, id);
        b.entity = e;
        b.componentId = id;
        b.componentName = componentName;
        b.type ??= runtime.Types.Of(b.GetType());
        b.order = b.type?.Order ?? 0;
        b.seq = nextSeq++;
        e.components.Add(b);
        if (b is Transform t && e.transform == null) e.transform = t;
        if (inPhase) added.Add(b); else InsertSorted(b);
        if (data != null) ApplySaved(b, data);
        if (lifecycle && e.hierarchyActive)
        {
            Call(b, Phase.Awake);
            if (b.enabled && !b.faulted) Call(b, Phase.OnEnable);
        }
        return b;
    }

    // Unity turns an object's Transform into a RectTransform when one is added: it takes the old one's place and values
    Behaviour ReplaceTransform(Entity e, Transform t, ObjectId id)
    {
        var old = e.transform;
        t.entity = e;
        t.componentId = id;
        t.type ??= runtime.Types.Of(t.GetType());
        t.order = old.order;
        t.seq = old.seq;
        t.localPosition = old.localPosition; t.localRotation = old.localRotation; t.localScale = old.localScale;
        int at = e.components.IndexOf(old);
        e.components[at < 0 ? 0 : at] = t;
        int bi = behaviours.IndexOf(old);
        if (bi >= 0) behaviours[bi] = t;
        toStart.Remove(old);
        e.transform = t;
        old.destroyed = true;
        return t;
    }

    void InsertSorted(Behaviour b)
    {
        int lo = 0, hi = behaviours.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            var m = behaviours[mid];
            if (m.order < b.order || (m.order == b.order && m.seq < b.seq)) lo = mid + 1; else hi = mid;
        }
        behaviours.Insert(lo, b);
        toStart.Add(b);
    }

    static void Attach(Entity e, Entity parent, int index)
    {
        e.parent = parent;
        e.hierarchyActive = e.selfActive && (parent?.hierarchyActive ?? true);
        var list = parent == null ? e.scene.roots : parent.children;
        if (index < 0 || index > list.Count) list.Add(e); else list.Insert(index, e);
    }

    // ---- live changes (scripts and the live bridge) ----

    /// <summary>Marks a script's object: when (play time) and by whose script, for the editor's "at 01:52 by Bard".</summary>
    void Spawned(Entity e)
    {
        e.spawned = true;
        e.spawnedAt = runtime.Seconds;
        e.spawnedBy = runtime.running;
    }

    /// <summary>A script's new object: live only, never saved.</summary>
    public Entity Spawn(string name, Entity parent = null) => Join(new Entity(ObjectId.New(), name), parent);

    /// <summary>Takes in an object made by a script (a new one has no scene yet).</summary>
    internal Entity Join(Entity e, Entity parent = null)
    {
        e.scene = this; Spawned(e);
        entities[e.id] = e;
        Attach(e, parent, -1);
        AddBehaviour(e, new Transform(), ObjectId.New(), null, null);
        return e;
    }

    /// <summary>A script's new object with these components added in order (Unity's <c>new GameObject(name,
    /// typeof(A), typeof(B))</c>).</summary>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "the game's behaviour types are rooted in the player build")]
    public Entity Spawn(string name, params Type[] components)
    {
        var e = Spawn(name);
        foreach (var t in components) e.AddComponent(t);
        return e;
    }

    /// <summary>Unity's Instantiate on a live object (see <see cref="Cloning"/>): a copy of <paramref name="source"/>
    /// and its children under <paramref name="parent"/>, awake and enabled.</summary>
    public Entity Clone(Entity source, Entity parent = null, bool worldPositionStays = false, System.Numerics.Vector3? position = null, System.Numerics.Quaternion rotation = default)
        => Cloning.Clone(this, source, parent, worldPositionStays, position, position == null ? System.Numerics.Quaternion.Identity : rotation);

    /// <summary>A script's object made with no components yet (not even a Transform) and no lifecycle run.</summary>
    internal Entity Adopt(string name, Entity parent, bool active, int layer)
    {
        var e = new Entity(ObjectId.New(), name) { scene = this, selfActive = active, layerValue = layer };
        Spawned(e);
        entities[e.id] = e;
        Attach(e, parent, -1);
        return e;
    }

    /// <summary>Awake, then OnEnable, for every behaviour of these objects that is switched on (Unity's order for a
    /// batch: all Awakes first).</summary>
    internal void Wake(List<Entity> made)
    {
        foreach (var e in made) if (e.transform == null) AddBehaviour(e, new Transform(), ObjectId.New(), null, null, lifecycle: false);
        foreach (var e in made) if (e.hierarchyActive) for (int i = 0; i < e.components.Count; i++) Call(e.components[i], Phase.Awake);
        foreach (var e in made) if (e.hierarchyActive) for (int i = 0; i < e.components.Count; i++) { var b = e.components[i]; if (b.enabled && !b.faulted && !b.destroyed) Call(b, Phase.OnEnable); }
    }

    /// <summary>One saved object, built live with its lifecycle (the live bridge, after a create command).</summary>
    public Entity Instantiate(ObjectData o, int index = -1)
    {
        var e = Make(o, index);
        Finish(new List<(Entity, ObjectData)> { (e, o) });
        return e;
    }

    /// <summary>Saved objects, parents before children, built live together with their lifecycle (the first one goes
    /// at <paramref name="index"/> among its siblings). <paramref name="spawned"/> marks them as the game's own, not
    /// the scene's: a <c>now create</c> while running.</summary>
    public Entity Instantiate(IReadOnlyList<ObjectData> objects, int index = -1, bool spawned = false)
    {
        var made = new List<(Entity, ObjectData)>(objects.Count);
        for (int i = 0; i < objects.Count; i++)
        {
            var e = Make(objects[i], i == 0 ? index : -1);
            e.spawned = spawned;
            made.Add((e, objects[i]));
        }
        Finish(made);
        return made.Count > 0 ? made[0].Item1 : null;
    }

    /// <summary>A prefab's objects built live as a script's (never saved), with every object and component ID passed
    /// through <paramref name="ids"/> (the network module gives each copy the same IDs on every machine). The first
    /// root is placed at <paramref name="position"/> before Awake, and returned.</summary>
    public Entity SpawnPrefab(SceneData prefab, Func<ObjectId, ObjectId> ids, System.Numerics.Vector3 position)
    {
        var made = new List<(Entity, ObjectData)>(prefab.Count);
        // the prefab's own objects and components: a field naming one of them names the copy's (a player's controller
        // and its own body's collider), not the prefab's ID (which would find nothing, or another copy)
        var own = new HashSet<ObjectId>();
        foreach (var src in prefab.DepthFirst()) { own.Add(src.Id); foreach (var c in src.Components) own.Add(c.Id); }
        foreach (var src in prefab.DepthFirst())
        {
            var o = new ObjectData { Id = ids(src.Id), Name = src.Name, Parent = src.Parent.IsNone ? ObjectId.None : ids(src.Parent) };
            o.Active = src.Active;
            o.Layer = src.Layer;
            foreach (var c in src.Components)
            {
                var copy = new ComponentData { Id = ids(c.Id), Type = c.Type, Name = c.Name };
                foreach (var f in c.Fields) copy.Fields.Add(new(f.Key, Follow(f.Value, own, ids)));
                o.Components.Add(copy);
            }
            var e = Make(o);
            Spawned(e);
            made.Add((e, o));
        }
        if (made.Count == 0) return null;
        var root = made[0].Item1;
        root.transform.localPosition = position;
        Finish(made);
        // the saved localPosition was applied in Finish: place it again
        root.transform.localPosition = position;
        return root;
    }

    /// <summary><paramref name="v"/> with every reference to one of <paramref name="own"/> passed through
    /// <paramref name="ids"/>, in arrays and objects too; the same value when there's none.</summary>
    static Value Follow(Value v, HashSet<ObjectId> own, Func<ObjectId, ObjectId> ids)
    {
        if (v == null) return null;
        if (v.IsRef) return own.Contains(v.RefId) ? Value.Ref(ids(v.RefId), v.RefPath) : v;
        if (v.Kind is not (ValueKind.Array or ValueKind.Object) || v.IsAsset) return v;
        Value[] changed = null;
        for (int i = 0; i < v.Count; i++)
        {
            var was = v[i];
            var now = Follow(was, own, ids);
            if (ReferenceEquals(now, was) && changed == null) continue;
            if (changed == null) { changed = new Value[v.Count]; for (int j = 0; j < i; j++) changed[j] = v[j]; }
            changed[i] = now;
        }
        if (changed == null) return v;
        if (v.Kind == ValueKind.Array) return Value.Array(changed);
        var members = new KeyValuePair<string, Value>[v.Count];
        for (int i = 0; i < v.Count; i++) members[i] = new(v.KeyAt(i), changed[i]);
        return Value.Object(members);
    }

    /// <summary>A saved component added to a live object (the live bridge): fields, Awake, OnEnable; Start next frame.</summary>
    public Behaviour AddSaved(Entity e, ComponentData c)
    {
        var b = MakeComponent(e, c);
        ApplySaved(b, c);
        Call(b, Phase.Awake);
        if (b.enabled && !b.faulted) Call(b, Phase.OnEnable);
        return b;
    }

    /// <summary>Hot reload: a behaviour back from data (its type had been missing) in its data's place, with its saved
    /// fields, Awake and OnEnable now and Start next frame, as if just added.</summary>
    internal void Revive(Behaviour b, ComponentData saved)
    {
        b.awake = false; b.started = false; b.faulted = false;
        if (!toStart.Contains(b)) toStart.Add(b);
        ApplySaved(b, saved);
        if (!b.entity.hierarchyActive) return;
        Call(b, Phase.Awake);
        if (b.enabled && !b.faulted) Call(b, Phase.OnEnable);
    }

    /// <summary>`reset Oak`: the live object (and its children) thrown away and built again from saved data, with
    /// Awake and OnEnable; Start next frame.</summary>
    public Entity Rebuild(SceneData saved, ObjectId id)
    {
        var o = saved.Get(id) ?? throw new KeyNotFoundException($"no saved object {id}");
        var old = Find(id);
        int index = -1;
        if (old != null)
        {
            var list = old.parent == null ? roots : old.parent.children;
            index = list.IndexOf(old);
            Destroy(old);
        }
        var made = new List<(Entity, ObjectData)>();
        void Add(ObjectData x, int at)
        {
            made.Add((Make(x, at), x));
            foreach (var ch in x.Children) Add(saved.Get(ch), -1);
        }
        Add(o, index);
        Finish(made);
        return Find(id);
    }

    /// <summary>Runs Start now for behaviours waiting for it (bookmark jumps, so restored values aren't overwritten
    /// by Start on the next frame).</summary>
    public void StartNow() => StartPending();

    public void Destroy(Entity e)
    {
        // its scripts' OnDisable and OnDestroy may destroy it again, its parent, its children or its other components: each
        // goes once, and the lists are read afresh after every call
        if (e.destroyed || e.destroying) return;
        if (e.scene != null && e.scene != this) { e.scene.Destroy(e); return; }   // another scene's: it goes from there
        e.destroying = true;
        for (int i = e.children.Count - 1; i >= 0; i = Math.Min(i, e.children.Count) - 1) Destroy(e.children[i]);
        for (int calls = 0; calls < 1000 && NextToDestroy(e) is { } b; calls++) DestroyBehaviour(b, detach: false);
        e.destroyed = true;
        entities.Remove(e.id);
        (e.parent == null ? roots : e.parent.children).Remove(e);
    }

    static Behaviour NextToDestroy(Entity e)
    {
        var cs = e.components;
        for (int i = 0; i < cs.Count; i++) if (!cs[i].destroyed && !cs[i].destroying) return cs[i];
        return null;
    }

    /// <summary>Destroys everything (the scene is unloading), what its scripts make on the way out too.</summary>
    internal void DestroyAll()
    {
        for (int pass = 0; pass < 8 && roots.Count > 0; pass++)
            for (int i = roots.Count - 1; i >= 0; i = Math.Min(i, roots.Count) - 1) Destroy(roots[i]);
        if (roots.Count == 0) return;
        runtime.Warn($"{name}: its scripts kept making objects as it unloaded; {roots.Count} let go without OnDestroy");
        roots.Clear();
        entities.Clear();
    }

    public void Destroy(Behaviour b) => DestroyBehaviour(b, detach: true);

    /// <summary>Unity's Destroy of anything else (a mesh, a material made in code): nothing to do, the collector takes
    /// it once nothing holds it.</summary>
    public void Destroy(object thing)
    {
        if (thing is Entity e) Destroy(e);
        else if (thing is Behaviour b) Destroy(b);
    }

    /// <summary>Unity's Scene.IsValid: true while the scene is loaded in its runtime.</summary>
    public bool IsValid() => runtime.Scenes.Contains(this);

    void DestroyBehaviour(Behaviour b, bool detach)
    {
        if (b.destroyed || b.destroying) return;
        if (b.entity.scene != null && b.entity.scene != this) { b.entity.scene.DestroyBehaviour(b, detach); return; }
        b.destroying = true;
        if (b.awake && b.enabled && !b.faulted && b.entity.hierarchyActive) Call(b, Phase.OnDisable);
        if (b.awake) Call(b, Phase.OnDestroy);
        b.destroyed = true;
        destroyedCount++;
        if (detach) b.entity.components.Remove(b);
    }

    public void Reparent(Entity e, Entity parent, int index = -1)
    {
        runtime.Reparenting(e);
        (e.parent == null ? roots : e.parent.children).Remove(e);
        bool was = e.hierarchyActive;
        Attach(e, parent, index);
        if (was != e.hierarchyActive) { e.hierarchyActive = was; ActiveChanged(e); }
        if (e.transform != null) runtime.Written(e.transform, "parent");
    }

    /// <summary>An object was switched on or off (or moved under a parent that is): its subtree's behaviours get Awake
    /// (the first time), OnEnable or OnDisable, top down, as in Unity.</summary>
    internal void ActiveChanged(Entity e) => Propagate(e, e.parent?.hierarchyActive ?? true);

    void Propagate(Entity e, bool parentActive)
    {
        bool now = e.selfActive && parentActive;
        if (now == e.hierarchyActive) return;
        e.hierarchyActive = now;
        var cs = e.components;
        for (int i = 0; i < cs.Count; i++)
        {
            var b = cs[i];
            if (b.destroyed || b.faulted) continue;
            if (now)
            {
                if (!b.awake) Call(b, Phase.Awake);
                if (b.enabled && !b.faulted && e.hierarchyActive) Call(b, Phase.OnEnable);
            }
            else if (b.awake && b.enabled) Call(b, Phase.OnDisable);
        }
        for (int i = 0; i < e.children.Count; i++) Propagate(e.children[i], now);
    }

    internal void EnabledChanged(Behaviour b)
    {
        if (!b.awake || b.destroyed || b.faulted || !b.entity.hierarchyActive) return;
        Call(b, b.enabled ? Phase.OnEnable : Phase.OnDisable);
    }

    // ---- fields ----

    public Behaviour Component(ObjectId obj, ObjectId component) => Find(obj)?.GetComponent(component);

    /// <summary>A live field as a value (what `live Oak.Collider.size` answers).</summary>
    public Value Read(Behaviour b, string field)
    {
        if (b is DataComponent d) return d.Get(field);
        var binding = b.type?.Field(field) ?? throw new KeyNotFoundException($"{b} has no field \"{field}\"");
        return binding.Get(b);
    }

    /// <summary>Sets a live field from a value (null = the code's default) and, when <paramref name="notify"/>, runs
    /// OnFieldChanged. Returns false if the field is only read at startup.</summary>
    public bool Write(Behaviour b, string field, Value v, bool notify)
    {
        if (b is DataComponent d) { d.Set(field, v); return true; }
        var binding = b.type?.Field(field);
        if (binding == null && field == EnabledKey) { b.enabled = v == null || v.Kind != ValueKind.Bool || v.AsBool; return true; }
        if (binding == null) { runtime.Warn($"{b}: no public field \"{field}\""); return true; }
        binding.Set(b, v, b.type.Default(field));
        runtime.Written(b, field);
        if (notify && b.awake && !b.destroyed && !b.faulted) Call(b, Phase.OnFieldChanged, field);
        else if (notify) Validate(b, again: true);   // asleep (stopped, or switched off): the editor still validates
        return !binding.StartupOnly;
    }

    /// <summary>The live scene as scene data: every object (spawned ones too) with every authorable field's live value.
    /// For state dumps and bookmarks; never saved over the scene file.</summary>
    public SceneData Dump()
    {
        var s = new SceneData { Name = name };
        foreach (var r in roots) DumpEntity(s, r);
        return s;
    }

    void DumpEntity(SceneData s, Entity e)
    {
        var o = new ObjectData { Id = e.id, Name = e.name, Parent = e.parent?.id ?? ObjectId.None };
        o.Active = e.selfActive;
        o.Layer = e.layerValue;
        foreach (var b in e.components)
        {
            if (b.destroyed) continue;
            var c = new ComponentData { Id = b.componentId, Type = b.TypeName, Name = b.componentName };
            if (b is DataComponent d) c.Fields.AddRange(d.fields);
            else if (b.type != null) foreach (var f in b.type.Fields) c.Fields.Add(new(f.Name, f.Get(b)));
            o.Components.Add(c);
        }
        s.Insert(o, -1);
        foreach (var ch in e.children) DumpEntity(s, ch);
    }

    /// <summary>One running object (a spawned one, say) as scene data, into <paramref name="into"/>: its components with
    /// every authorable field's live value, and its children's ids. The caller keeps one <see cref="ObjectData"/> and its
    /// lists and component records are reused, so reading the same object again makes none; the values themselves are
    /// read fresh (a field read boxes), so read when something changed or a few times a second, as the inspector does.
    /// A list longer than <paramref name="longList"/> keeps the value it had (the game rarely moves those, and reading
    /// one makes thousands of values). False if it isn't running.</summary>
    public bool ReadObject(ObjectId id, ObjectData into, int longList = 256)
    {
        var e = Find(id);
        if (e == null || e.destroyed) return false;
        bool same = into.Id == id;
        into.Id = id;
        if (!ReferenceEquals(into.Name, e.name)) into.Name = e.name;
        into.Parent = e.parent?.id ?? ObjectId.None;
        if (into.Active != e.selfActive) into.Active = e.selfActive;
        if (into.Layer != e.layerValue) into.Layer = e.layerValue;
        into.Children.Clear();
        foreach (var ch in e.children) if (!ch.destroyed) into.Children.Add(ch.id);
        int n = 0;
        foreach (var b in e.components)
        {
            if (b.destroyed) continue;
            ComponentData c;
            if (n < into.Components.Count && into.Components[n].Id == b.componentId && into.Components[n].Type == b.TypeName) c = into.Components[n];
            else
            {
                c = new ComponentData { Id = b.componentId, Type = b.TypeName };
                if (n < into.Components.Count) into.Components[n] = c; else into.Components.Add(c);
            }
            c.Name = b.componentName;
            n++;
            if (b is DataComponent d)
            {
                c.Fields.Clear();
                c.Fields.AddRange(d.fields);
                continue;
            }
            if (b.type == null) { c.Fields.Clear(); continue; }
            var fields = b.type.Fields;
            if (c.Fields.Count > fields.Count) c.Fields.RemoveRange(fields.Count, c.Fields.Count - fields.Count);
            for (int i = 0; i < fields.Count; i++)
            {
                var f = fields[i];
                bool have = i < c.Fields.Count && ReferenceEquals(c.Fields[i].Key, f.Name);
                if (same && have && c.Fields[i].Value is { Kind: ValueKind.Array } list && list.Count > longList) continue;
                var v = f.Get(b);
                if (i < c.Fields.Count) c.Fields[i] = new(f.Name, v); else c.Fields.Add(new(f.Name, v));
            }
        }
        while (into.Components.Count > n) into.Components.RemoveAt(into.Components.Count - 1);
        return true;
    }

    /// <summary>Fields where live differs from saved: what scripts changed since the objects were built.</summary>
    public List<FieldDiff> Diff(SceneData saved)
    {
        var list = new List<FieldDiff>();
        foreach (var o in saved.DepthFirst())
        {
            var e = Find(o.Id);
            if (e == null) { list.Add(new FieldDiff(o.Id, saved.PathOf(o.Id), null, null, "(object)", Value.Of("saved"), Value.Of("not live"))); continue; }
            foreach (var c in o.Components)
            {
                var b = e.GetComponent(c.Id);
                if (b == null) { list.Add(new FieldDiff(o.Id, saved.PathOf(o.Id), c.Type, c.Id, "(component)", Value.Of("saved"), Value.Of("not live"))); continue; }
                if (b is DataComponent d)
                {
                    foreach (var f in c.Fields) if (!FieldBinding.Same(f.Value, d.Get(f.Key))) list.Add(new FieldDiff(o.Id, saved.PathOf(o.Id), c.Type, c.Id, f.Key, f.Value, d.Get(f.Key)));
                    continue;
                }
                foreach (var f in b.type.Fields)
                {
                    var sv = c.Get(f.Name) ?? FieldBinding.ToValue(b.type.Default(f.Name), f.FieldType);
                    var lv = f.Get(b);
                    if (!FieldBinding.Same(sv, lv)) list.Add(new FieldDiff(o.Id, saved.PathOf(o.Id), c.Type, c.Id, f.Name, sv, lv));
                }
            }
        }
        foreach (var e in entities.Values)
            if (e.spawned && !e.destroyed) list.Add(new FieldDiff(e.id, e.path, null, null, "(object)", Value.Of("not saved"), Value.Of("spawned")));
        return list;
    }

    // ---- phases ----

    internal void StartPending()
    {
        if (toStart.Count == 0) return;
        // Start in phase order too: [Order], then scene order (insertion sort: short list, no allocation)
        for (int i = 1; i < toStart.Count; i++)
        {
            var x = toStart[i];
            int j = i - 1;
            while (j >= 0 && (toStart[j].order > x.order || (toStart[j].order == x.order && toStart[j].seq > x.seq))) { toStart[j + 1] = toStart[j]; j--; }
            toStart[j + 1] = x;
        }
        inPhase = true;
        for (int i = 0; i < toStart.Count; i++)
        {
            var b = toStart[i];
            if (b.started || b.destroyed || b.faulted || !b.awake || !b.enabled || !b.entity.hierarchyActive) continue;
            b.started = true;
            Call(b, Phase.Start);
        }
        inPhase = false;
        // keep the ones that couldn't start yet (disabled): they start when enabled
        int keep = 0;
        for (int i = 0; i < toStart.Count; i++) if (!toStart[i].started && !toStart[i].destroyed) toStart[keep++] = toStart[i];
        toStart.RemoveRange(keep, toStart.Count - keep);
        JoinAdded();
    }

    internal void Run(Phase phase)
    {
        inPhase = true;
        int n = behaviours.Count;
        int p = phase == Phase.FixedUpdate ? 0 : phase == Phase.Update ? 1 : phase == Phase.LateUpdate ? 2 : -1;
        int statPhase = Kettle.Platform.Profiler.Stats ? p : -1;
        for (int i = 0; i < n && i < behaviours.Count; i++)
        {
            var b = behaviours[i];
            if (b.destroyed || b.faulted || !b.enabled || !b.started || !b.entity.hierarchyActive) continue;
            if (p >= 0 && b.type != null && !b.type.phaseUse[p]) continue;   // the type has no such phase of its own
            if (statPhase < 0 || b.type == null) { Call(b, phase); continue; }
            // --stats: each script type's phase, timed with the bytes it allocated
            long t = Kettle.Platform.Profiler.StatStart(out long bytes);
            Call(b, phase);
            Kettle.Platform.Profiler.StatEnd(b.type.StatSlot(statPhase), t, bytes);
        }
        inPhase = false;
        JoinAdded();
    }

    void JoinAdded()
    {
        if (added.Count == 0) return;
        for (int i = 0; i < added.Count; i++) InsertSorted(added[i]);
        added.Clear();
    }

    /// <summary>Hot reload: each old instance in the map is replaced by its new one, wherever it is kept.</summary>
    internal void Swap(Dictionary<object, object> map, SwapReport report)
    {
        static void In(List<Behaviour> list, Dictionary<object, object> map)
        {
            for (int i = 0; i < list.Count; i++) if (map.TryGetValue(list[i], out var n)) list[i] = (Behaviour)n;
        }
        In(behaviours, map); In(added, map); In(toStart, map);
        StopSwappedCoroutines(map, report);
        foreach (var e in entities.Values)
        {
            In(e.components, map);
            if (e.transform != null && map.TryGetValue(e.transform, out var t)) e.transform = (Transform)t;
        }
    }

    /// <summary>Hot reload: [Order] may have changed.</summary>
    internal void Resort()
    {
        behaviours.Sort((a, b) => a.order != b.order ? a.order.CompareTo(b.order) : a.seq.CompareTo(b.seq));
    }

    readonly List<(object thing, double at)> destroyLater = new();

    /// <summary>Destroys an object or component once <paramref name="seconds"/> of game time have passed.</summary>
    public void DestroyLater(object thing, float seconds) => destroyLater.Add((thing, runtime.Seconds + seconds));

    internal void EndFrame()
    {
        for (int i = destroyLater.Count - 1; i >= 0; i--)
            if (destroyLater[i].at <= runtime.Seconds)
            {
                var thing = destroyLater[i].thing;
                destroyLater.RemoveAt(i);
                Destroy(thing);
            }
        if (destroyedCount == 0) return;
        behaviours.RemoveAll(IsDestroyed);
        foreach (var e in entities.Values) e.components.RemoveAll(IsDestroyed);
        destroyedCount = 0;
    }

    static readonly Predicate<Behaviour> IsDestroyed = b => b.destroyed;

    void Call(Behaviour b, Phase phase, string field = null)
    {
        if (phase == Phase.Awake)
        {
            if (b.awake) return;
            // stopped, a game script without [ExecuteAlways] sleeps: it never wakes, so nothing else of it runs either
            // (the editor still validates it as it loads, as Unity's does)
            if (!runtime.Playing && b.type is { RunsStopped: false }) { Validate(b); return; }
        }
        else if (phase != Phase.OnFieldChanged && !b.awake) return;   // asleep: no OnEnable, Start or anything after
        // --stats: a script type's Awake, OnEnable and Start are timed too (a scene's load is mostly them)
        // a script whose callback leads back to itself without end (an OnEnable that switches its object off, whose OnDisable
        // switches it on; an Awake that copies its own object): stopped here, since a stack overflow can't be caught
        if (runtime.TooDeep())
        {
            b.faulted = true;
            runtime.Error($"{b}.{phase} is called from inside itself, too deep; switched off, the game keeps running", null);
            return;
        }
        int slot = !Kettle.Platform.Profiler.Stats || b.type == null ? -1 : phase switch { Phase.Awake => 3, Phase.OnEnable => 4, Phase.Start => 5, _ => -1 };
        long t = 0, bytes = 0;
        if (slot >= 0) t = Kettle.Platform.Profiler.StatStart(out bytes);
        var was = runtime.running;
        runtime.running = b;
        runtime.depth++;
        try
        {
            switch (phase)
            {
                case Phase.Awake: b.awake = true; if (runtime.Editing && !b.validated) { b.validated = true; b.OnValidate(); } b.Awake(); break;
                case Phase.OnEnable: b.OnEnable(); break;
                case Phase.Start: b.Start(); break;
                case Phase.FixedUpdate: b.FixedUpdate(); break;
                case Phase.Update: b.Update(); break;
                case Phase.LateUpdate: b.LateUpdate(); break;
                case Phase.OnDisable: b.OnDisable(); break;
                case Phase.OnDestroy: b.OnDestroy(); break;
                case Phase.OnFieldChanged: b.OnFieldChanged(field); if (runtime.Editing) b.OnValidate(); break;
            }
        }
        catch (Exception ex)
        {
            b.faulted = true;
            runtime.Fault(b, phase.ToString(), ex);
        }
        finally { runtime.running = was; runtime.depth--; }
        if (slot >= 0) Kettle.Platform.Profiler.StatEnd(b.type.StatSlot(slot), t, bytes);
    }

    /// <summary>Hot reload: an old behaviour switches off before the swap (OnDisable, if it is on and awake).</summary>
    internal void ReloadDisable(Behaviour b)
    {
        if (b.awake && b.enabled && !b.faulted && !b.destroyed && b.entity is { hierarchyActive: true }) Call(b, Phase.OnDisable);
    }

    /// <summary>Hot reload: its new instance switches on after it (OnEnable, if it is on and awake).</summary>
    internal void ReloadEnable(Behaviour b)
    {
        if (b.awake && b.enabled && !b.faulted && !b.destroyed && b.entity is { hierarchyActive: true }) Call(b, Phase.OnEnable);
    }

    /// <summary>OnValidate in the editor only (Unity never calls it in a built game): once as a behaviour loads, then
    /// on each edit of its fields.</summary>
    internal void Validate(Behaviour b, bool again = false)
    {
        if (!runtime.Editing || b.faulted || b.destroyed || (b.validated && !again)) return;
        b.validated = true;
        try { b.OnValidate(); }
        catch (Exception ex) { b.faulted = true; runtime.Fault(b, "OnValidate", ex); }
    }
}

public sealed record FieldDiff(ObjectId Object, string Path, string Type, ObjectId? Component, string Field, Value Saved, Value Live)
{
    public override string ToString() => $"{Path}{(Type != null ? "." + Type : "")}{(Field.StartsWith('(') ? " " + Field : "." + Field)}: saved {Saved?.ToJson()}, live {Live?.ToJson()}";
}

/// <summary>A scene's own random numbers: seeded, so deterministic mode replays exactly. xorshift64*; no allocation.</summary>
public sealed class SceneRandom
{
    ulong s;
    public SceneRandom(ulong seed) { Seed(seed); }
    public void Seed(ulong seed) { s = seed == 0 ? 0x9E3779B97F4A7C15UL : seed; }
    /// <summary>The generator's state, for bookmarks.</summary>
    public ulong State { get => s; set => s = value == 0 ? 0x9E3779B97F4A7C15UL : value; }
    public ulong Next() { s ^= s >> 12; s ^= s << 25; s ^= s >> 27; return s * 2685821657736338717UL; }
    /// <summary>In [0, 1).</summary>
    public float value => (Next() >> 40) * (1f / (1 << 24));
    public float Range(float min, float max) => min + (max - min) * value;
    /// <summary>In [min, max).</summary>
    public int Range(int min, int max) => max <= min ? min : min + (int)(Next() % (ulong)(max - min));
    /// <summary>A point in the unit circle, evenly spread.</summary>
    public System.Numerics.Vector2 insideUnitCircle
    {
        get { float a = value * MathF.Tau, r = MathF.Sqrt(value); return new(r * MathF.Cos(a), r * MathF.Sin(a)); }
    }
    /// <summary>A point on the unit sphere, evenly spread.</summary>
    public System.Numerics.Vector3 onUnitSphere
    {
        get { float z = value * 2 - 1, a = value * MathF.Tau, r = MathF.Sqrt(MathF.Max(0, 1 - z * z)); return new(r * MathF.Cos(a), r * MathF.Sin(a), z); }
    }
    /// <summary>A point in the unit sphere, evenly spread.</summary>
    public System.Numerics.Vector3 insideUnitSphere => onUnitSphere * MathF.Cbrt(value);
    /// <summary>A rotation, evenly spread.</summary>
    public System.Numerics.Quaternion rotationUniform
    {
        get
        {
            float u = value, v = value * MathF.Tau, w = value * MathF.Tau, a = MathF.Sqrt(1 - u), b = MathF.Sqrt(u);
            return new(a * MathF.Sin(v), a * MathF.Cos(v), b * MathF.Sin(w), b * MathF.Cos(w));
        }
    }
}
