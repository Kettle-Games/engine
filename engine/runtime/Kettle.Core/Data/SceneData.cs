namespace Kettle;

/// <summary>A saved scene: what is in the file, nothing else. Objects form a hierarchy (roots in order, each object's
/// children in order). The kernel edits it through commands; the runtime builds live scenes from it.</summary>
public sealed class SceneData
{
    public string Name;
    readonly Dictionary<ObjectId, ObjectData> objects = new();
    public readonly List<ObjectId> Roots = new();

    // every component's ID → the object holding it: kept as objects come and go (Insert, RemoveLeaf) and as their
    // component lists change (ComponentList tells its object's scene), so whether an ID is taken is one lookup
    readonly Dictionary<ObjectId, ObjectData> componentOwners = new();

    public int Count => objects.Count;
    public IEnumerable<ObjectData> Objects => objects.Values;
    public ObjectData Get(ObjectId id) => objects.TryGetValue(id, out var o) ? o : null;
    public bool Contains(ObjectId id) => objects.ContainsKey(id);

    /// <summary>The sibling list an object sits in: its parent's children, or the roots.</summary>
    public List<ObjectId> SiblingsOf(ObjectId parent) => parent.IsNone ? Roots : objects[parent].Children;

    /// <summary>Adds an object (without children) under <paramref name="o"/>.Parent at <paramref name="index"/>
    /// (-1 = last).</summary>
    public void Insert(ObjectData o, int index)
    {
        if (objects.ContainsKey(o.Id)) throw new InvalidOperationException($"object {o.Id} already exists");
        var siblings = SiblingsOf(o.Parent);
        objects[o.Id] = o;
        siblings.Insert(index < 0 || index > siblings.Count ? siblings.Count : index, o.Id);
        o.Scene = this;
        foreach (var c in o.Components) Holds(c, o);
    }

    /// <summary>Removes an object that has no children left. Returns the index it had among its siblings.</summary>
    public int RemoveLeaf(ObjectId id)
    {
        var o = objects[id];
        if (o.Children.Count > 0) throw new InvalidOperationException($"object {id} still has children");
        var siblings = SiblingsOf(o.Parent);
        int i = siblings.IndexOf(id);
        siblings.RemoveAt(i);
        objects.Remove(id);
        foreach (var c in o.Components) Lets(c, o);
        if (o.Scene == this) o.Scene = null;
        return i;
    }

    /// <summary>Whether a component in this scene has <paramref name="id"/>: one lookup. A hit is checked against the
    /// object said to hold it (and looked for the slow way if that object no longer does). A component's ID is given
    /// before it joins a scene, as the reader and the commands do; one changed in place afterwards isn't followed.</summary>
    public bool UsesComponentId(ObjectId id)
    {
        if (!componentOwners.TryGetValue(id, out var o)) return false;
        if (objects.TryGetValue(o.Id, out var same) && same == o)
            foreach (var c in o.Components) if (c.Id == id) return true;
        componentOwners.Remove(id);
        foreach (var x in objects.Values)
            foreach (var c in x.Components)
                if (c.Id == id) { componentOwners[id] = x; return true; }
        return false;
    }

    internal void Holds(ComponentData c, ObjectData o) => componentOwners[c.Id] = o;
    internal void Lets(ComponentData c, ObjectData o)
    {
        if (componentOwners.TryGetValue(c.Id, out var x) && x == o) componentOwners.Remove(c.Id);
    }

    /// <summary>Depth-first, in sibling order: the file's order and the hierarchy's.</summary>
    public IEnumerable<ObjectData> DepthFirst()
    {
        var stack = new Stack<(List<ObjectId> list, int i)>();
        stack.Push((Roots, 0));
        while (stack.Count > 0)
        {
            var (list, i) = stack.Pop();
            if (i >= list.Count) continue;
            stack.Push((list, i + 1));
            var o = objects[list[i]];
            yield return o;
            stack.Push((o.Children, 0));
        }
    }

    /// <summary>The object's path from the root by names ("World/Oak").</summary>
    public string PathOf(ObjectId id)
    {
        var parts = new List<string>();
        for (var o = Get(id); o != null; o = o.Parent.IsNone ? null : Get(o.Parent)) parts.Add(o.Name);
        parts.Reverse();
        return string.Join('/', parts);
    }

    /// <summary>Finds an object by path of names ("World/Oak"); the first match at each level.</summary>
    public ObjectData FindPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var list = Roots;
        ObjectData found = null;
        foreach (var name in path.Split('/'))
        {
            found = null;
            foreach (var id in list) if (objects[id].Name == name) { found = objects[id]; break; }
            if (found == null) return null;
            list = found.Children;
        }
        return found;
    }

    public bool IsAncestor(ObjectId ancestor, ObjectId of)
    {
        for (var o = Get(of); o != null && !o.Parent.IsNone; o = Get(o.Parent))
            if (o.Parent == ancestor) return true;
        return false;
    }
}

public sealed class ObjectData
{
    public ObjectId Id;
    public string Name = "";
    public ObjectId Parent;
    public readonly List<ObjectId> Children = new();
    public readonly ComponentList Components;
    /// <summary>The scene it's in (set by <see cref="SceneData.Insert"/>), told when its components change.</summary>
    internal SceneData Scene;

    public ObjectData() => Components = new ComponentList(this);
    /// <summary>Object-level members this engine doesn't know (kept, written back unchanged).</summary>
    public readonly List<KeyValuePair<string, Value>> Extra = new();

    /// <summary>Switched on: true unless saved as <c>"active": false</c>. Kept among <see cref="Extra"/>, so every
    /// tool that copies, diffs or merges objects carries it without knowing it.</summary>
    public bool Active
    {
        get { foreach (var m in Extra) if (m.Key == "active") return m.Value.Kind != ValueKind.Bool || m.Value.AsBool; return true; }
        set
        {
            Extra.RemoveAll(m => m.Key == "active");
            if (!value) Extra.Add(new("active", Value.Of(false)));
        }
    }

    /// <summary>Unity's layer, 0 to 31 (what physics queries mask by): 0 unless saved as <c>"layer"</c>. Kept among
    /// <see cref="Extra"/>, as <see cref="Active"/> is.</summary>
    public int Layer
    {
        get { foreach (var m in Extra) if (m.Key == "layer" && m.Value.Kind == ValueKind.Number) return (int)m.Value.AsNumber & 31; return 0; }
        set
        {
            Extra.RemoveAll(m => m.Key == "layer");
            if ((value & 31) != 0) Extra.Add(new("layer", Value.Of(value & 31)));
        }
    }

    public ComponentData GetComponent(ObjectId id) { foreach (var c in Components) if (c.Id == id) return c; return null; }

    /// <summary>The <paramref name="index"/>th component of <paramref name="type"/> (0 = the first).</summary>
    public ComponentData GetComponent(string type, int index = 0)
    {
        foreach (var c in Components) if (c.Type == type && index-- == 0) return c;
        return null;
    }

    public ComponentData GetComponentNamed(string type, string name)
    {
        foreach (var c in Components) if (c.Type == type && c.Name == name) return c;
        return null;
    }

    public override string ToString() => $"{Name} ({Id})";
}

/// <summary>A component's saved data: its type, its ID, an optional name (to tell several of one type apart), and
/// <b>only the fields that were authored</b>, in the order they were first set. A missing field uses the code's
/// default.</summary>
public sealed class ComponentData
{
    public ObjectId Id;
    public string Type;
    public string Name;
    public readonly List<KeyValuePair<string, Value>> Fields = new();

    public Value Get(string field) { foreach (var f in Fields) if (f.Key == field) return f.Value; return null; }

    public int IndexOf(string field) { for (int i = 0; i < Fields.Count; i++) if (Fields[i].Key == field) return i; return -1; }

    /// <summary>Sets a field (null clears it). A new field goes at <paramref name="insertAt"/> (-1 = last), so an undo
    /// puts a cleared field back where it was. Returns the old value (null if it wasn't authored).</summary>
    public Value Set(string field, Value value, int insertAt = -1)
    {
        int i = IndexOf(field);
        if (i >= 0)
        {
            var old = Fields[i].Value;
            if (value == null) Fields.RemoveAt(i); else Fields[i] = new(field, value);
            return old;
        }
        if (value != null) Fields.Insert(insertAt < 0 || insertAt > Fields.Count ? Fields.Count : insertAt, new(field, value));
        return null;
    }

    public ComponentData Clone()
    {
        var c = new ComponentData { Id = Id, Type = Type, Name = Name };
        c.Fields.AddRange(Fields);
        return c;
    }
}

/// <summary>An object's components: a list that tells the object's scene which component IDs come and go, so the
/// scene answers "is this ID taken?" in one lookup (<see cref="SceneData.UsesComponentId"/>).</summary>
public sealed class ComponentList : System.Collections.ObjectModel.Collection<ComponentData>
{
    readonly ObjectData owner;
    internal ComponentList(ObjectData owner) : base(new List<ComponentData>()) => this.owner = owner;

    /// <summary>List's own enumerator: <c>foreach</c> over an object's components allocates nothing.</summary>
    public new List<ComponentData>.Enumerator GetEnumerator() => ((List<ComponentData>)Items).GetEnumerator();

    protected override void InsertItem(int index, ComponentData item)
    {
        base.InsertItem(index, item);
        owner.Scene?.Holds(item, owner);
    }

    protected override void SetItem(int index, ComponentData item)
    {
        owner.Scene?.Lets(this[index], owner);
        base.SetItem(index, item);
        owner.Scene?.Holds(item, owner);
    }

    protected override void RemoveItem(int index)
    {
        owner.Scene?.Lets(this[index], owner);
        base.RemoveItem(index);
    }

    protected override void ClearItems()
    {
        if (owner.Scene != null) foreach (var c in this) owner.Scene.Lets(c, owner);
        base.ClearItems();
    }

    /// <summary>List's RemoveAll: removes every component <paramref name="match"/> picks; returns how many.</summary>
    public int RemoveAll(Predicate<ComponentData> match)
    {
        int n = 0;
        for (int i = Count - 1; i >= 0; i--) if (match(this[i])) { RemoveAt(i); n++; }
        return n;
    }
}
