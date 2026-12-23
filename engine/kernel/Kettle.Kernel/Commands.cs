namespace Kettle.Kernel;

/// <summary>
/// One named, validated edit. <see cref="Apply"/> checks everything first, then changes the saved data, adds its
/// <see cref="Delta"/>s and returns the command that undoes it. A command that throws <see cref="CommandError"/> has
/// changed nothing. Commands serialise to a canonical JSON form (<see cref="ToValue"/>) for the command log, the
/// recording stream and, later, the network.
/// </summary>
public abstract class Command
{
    public abstract string Op { get; }
    public abstract Command Apply(Workspace w, List<Delta> deltas);
    public abstract string Describe(Workspace w);
    public abstract Value ToValue();

    protected static Value Obj(params (string, Value)[] m) => Value.Object(m);
    protected static Value S(string s) => Value.Of(s);
    protected static Value Id(ObjectId id) => Value.Of(id.ToString());

    public static Command FromValue(Value v)
    {
        string op = v.Get("op").AsString;
        string scene = v.Get("scene")?.AsString;
        ObjectId Oid(string k) => v.Get(k) is { Kind: ValueKind.String } x ? ObjectId.Parse(x.AsString) : ObjectId.None;
        int Int(string k) => v.Get(k) is { Kind: ValueKind.Number } x ? (int)x.AsNumber : -1;
        return op switch
        {
            "create" => new CreateObject(scene, Snapshot.FromValue(v.Get("object")), Oid("parent"), Int("index")),
            "delete" => new DeleteObject(scene, Oid("object")),
            "rename" => new RenameObject(scene, Oid("object"), v.Get("name").AsString),
            "active" => new SetObjectActive(scene, Oid("object"), v.Get("active").AsBool),
            "reparent" => new ReparentObject(scene, Oid("object"), Oid("parent"), Int("index")),
            "add" => new AddComponent(scene, Oid("object"), Snapshot.ComponentFromValue(v.Get("component")), Int("index")),
            "remove" => new RemoveComponent(scene, Oid("object"), Oid("component")),
            "set" => new SetField(scene, Oid("object"), Oid("component"), v.Get("field").AsString, v.Get("value") is { IsNull: false } x ? x : null, Int("index")),
            "set item" => SetItem.FromValue(scene, v, Oid("object"), Oid("component")),
            "group" => new Group(v.Get("label").AsString, v.Get("commands").Items.Select(FromValue).ToList()),
            _ => Files.FromValue(op, v) ?? throw new FormatException("unknown command op " + op),
        };
    }
}

/// <summary>Commands addressed to one open scene.</summary>
public abstract class SceneCommand : Command
{
    public readonly string Scene;
    protected SceneCommand(string scene) { Scene = scene; }
    protected SceneData Data(Workspace w) => w.Scene(Scene).Data;

    protected static ObjectData Need(SceneData s, ObjectId id, string what = "object")
        => s.Get(id) ?? throw new CommandError($"no {what} {id}");

    protected static ComponentData NeedComponent(ObjectData o, ObjectId id)
        => o.GetComponent(id) ?? throw new CommandError($"{o.Name} has no component {id}");

    protected void Touch(Workspace w) => w.Scene(Scene).Dirty = true;
}

/// <summary>An object with its components and its children, all IDs kept: what delete takes away and create puts back.</summary>
public sealed class Snapshot
{
    public ObjectId Id;
    public string Name;
    public List<ComponentData> Components = new();
    public List<KeyValuePair<string, Value>> Extra = new();
    public List<Snapshot> Children = new();

    public static Snapshot Take(SceneData s, ObjectId id)
    {
        var o = s.Get(id);
        var snap = new Snapshot { Id = o.Id, Name = o.Name };
        foreach (var c in o.Components) snap.Components.Add(c.Clone());
        snap.Extra.AddRange(o.Extra);
        foreach (var child in o.Children) snap.Children.Add(Take(s, child));
        return snap;
    }

    public IEnumerable<ObjectId> AllIds()
    {
        yield return Id;
        foreach (var c in Components) yield return c.Id;
        foreach (var ch in Children) foreach (var x in ch.AllIds()) yield return x;
    }

    public Value ToValue() => Value.Object(
        ("id", Value.Of(Id.ToString())), ("name", Value.Of(Name)),
        ("components", Value.Array(Components.Select(ComponentToValue))),
        ("extra", Value.Object(Extra)),
        ("children", Value.Array(Children.Select(c => c.ToValue()))));

    public static Snapshot FromValue(Value v)
    {
        var s = new Snapshot { Id = ObjectId.Parse(v.Get("id").AsString), Name = v.Get("name").AsString };
        foreach (var c in v.Get("components").Items) s.Components.Add(ComponentFromValue(c));
        if (v.Get("extra") is { } e) s.Extra.AddRange(e.Members);
        foreach (var c in v.Get("children").Items) s.Children.Add(FromValue(c));
        return s;
    }

    public static Value ComponentToValue(ComponentData c)
    {
        var m = new List<(string, Value)> { ("type", Value.Of(c.Type)), ("id", Value.Of(c.Id.ToString())) };
        if (c.Name != null) m.Add(("name", Value.Of(c.Name)));
        m.Add(("fields", Value.Object(c.Fields)));
        return Value.Object(m.ToArray());
    }

    public static ComponentData ComponentFromValue(Value v)
    {
        var c = new ComponentData { Type = v.Get("type").AsString, Id = ObjectId.Parse(v.Get("id").AsString), Name = v.Get("name")?.AsString };
        c.Fields.AddRange(v.Get("fields").Members);
        return c;
    }
}

public sealed class CreateObject : SceneCommand
{
    public readonly Snapshot Object;
    public readonly ObjectId Parent;
    public readonly int Index;
    public CreateObject(string scene, Snapshot obj, ObjectId parent, int index = -1) : base(scene) { Object = obj; Parent = parent; Index = index; }
    public override string Op => "create";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var s = Data(w);
        if (!Parent.IsNone) Need(s, Parent, "parent");
        var ids = new HashSet<ObjectId>();
        foreach (var id in Object.AllIds())
        {
            if (id.IsNone) throw new CommandError("an object or component has no ID");
            if (!ids.Add(id) || s.Contains(id) || w.UsesComponentId(Scene, id)) throw new CommandError($"ID {id} is already in use");
        }
        if (string.IsNullOrEmpty(Object.Name)) throw new CommandError("an object needs a name");
        Insert(s, Object, Parent, Index, deltas);
        Touch(w);
        return new DeleteObject(Scene, Object.Id);
    }

    void Insert(SceneData s, Snapshot snap, ObjectId parent, int index, List<Delta> deltas)
    {
        var o = new ObjectData { Id = snap.Id, Name = snap.Name, Parent = parent };
        foreach (var c in snap.Components) o.Components.Add(c.Clone());
        o.Extra.AddRange(snap.Extra);
        s.Insert(o, index);
        deltas.Add(new Delta(DeltaKind.ObjectCreated, Scene, o.Id));
        foreach (var child in snap.Children) Insert(s, child, o.Id, -1, deltas);
    }

    public override string Describe(Workspace w) => $"create {Object.Name}";
    public override Value ToValue() => Obj(("op", S(Op)), ("scene", S(Scene)), ("object", Object.ToValue()), ("parent", Parent.IsNone ? Value.Null : Id(Parent)), ("index", Value.Of(Index)));
}

public sealed class DeleteObject : SceneCommand
{
    public readonly ObjectId Object;
    public DeleteObject(string scene, ObjectId obj) : base(scene) { Object = obj; }
    public override string Op => "delete";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var s = Data(w);
        var o = Need(s, Object);
        var snap = Snapshot.Take(s, Object);
        var parent = o.Parent;
        int index = s.SiblingsOf(parent).IndexOf(Object);
        Remove(s, Object, deltas);
        Touch(w);
        return new CreateObject(Scene, snap, parent, index);
    }

    void Remove(SceneData s, ObjectId id, List<Delta> deltas)
    {
        var o = s.Get(id);
        for (int i = o.Children.Count - 1; i >= 0; i--) Remove(s, o.Children[i], deltas);
        s.RemoveLeaf(id);
        deltas.Add(new Delta(DeltaKind.ObjectDeleted, Scene, id));
    }

    public override string Describe(Workspace w) => $"delete {w.Scene(Scene).Data.Get(Object)?.Name ?? Object.ToString()}";
    public override Value ToValue() => Obj(("op", S(Op)), ("scene", S(Scene)), ("object", Id(Object)));
}

public sealed class RenameObject : SceneCommand
{
    public readonly ObjectId Object;
    public readonly string Name;
    public RenameObject(string scene, ObjectId obj, string name) : base(scene) { Object = obj; Name = name; }
    public override string Op => "rename";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var o = Need(Data(w), Object);
        if (string.IsNullOrEmpty(Name)) throw new CommandError("an object needs a name");
        if (Name.Contains('/')) throw new CommandError("a name can't contain '/' (it separates path parts)");
        string old = o.Name;
        o.Name = Name;
        deltas.Add(new Delta(DeltaKind.ObjectRenamed, Scene, Object, Old: Value.Of(old), New: Value.Of(Name)));
        Touch(w);
        return new RenameObject(Scene, Object, old);
    }

    public override string Describe(Workspace w) => $"rename to {Name}";
    public override Value ToValue() => Obj(("op", S(Op)), ("scene", S(Scene)), ("object", Id(Object)), ("name", S(Name)));
}

/// <summary>Switches an object on or off (saved as <c>"active": false</c>); its children go with it.</summary>
public sealed class SetObjectActive : SceneCommand
{
    public readonly ObjectId Object;
    public readonly bool Active;
    public SetObjectActive(string scene, ObjectId obj, bool active) : base(scene) { Object = obj; Active = active; }
    public override string Op => "active";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var o = Need(Data(w), Object);
        bool old = o.Active;
        o.Active = Active;
        deltas.Add(new Delta(DeltaKind.ObjectActive, Scene, Object, Old: Value.Of(old), New: Value.Of(Active)));
        Touch(w);
        return new SetObjectActive(Scene, Object, old);
    }

    public override string Describe(Workspace w) => Active ? "switch on" : "switch off";
    public override Value ToValue() => Obj(("op", S(Op)), ("scene", S(Scene)), ("object", Id(Object)), ("active", Value.Of(Active)));
}

public sealed class ReparentObject : SceneCommand
{
    public readonly ObjectId Object, Parent;
    public readonly int Index;
    public ReparentObject(string scene, ObjectId obj, ObjectId parent, int index = -1) : base(scene) { Object = obj; Parent = parent; Index = index; }
    public override string Op => "reparent";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var s = Data(w);
        var o = Need(s, Object);
        if (!Parent.IsNone)
        {
            Need(s, Parent, "parent");
            if (Parent == Object || s.IsAncestor(Object, Parent)) throw new CommandError($"{o.Name} can't go inside itself");
        }
        var oldParent = o.Parent;
        var oldSiblings = s.SiblingsOf(oldParent);
        int oldIndex = oldSiblings.IndexOf(Object);
        oldSiblings.RemoveAt(oldIndex);
        o.Parent = Parent;
        var siblings = s.SiblingsOf(Parent);
        siblings.Insert(Index < 0 || Index > siblings.Count ? siblings.Count : Index, Object);
        deltas.Add(new Delta(DeltaKind.ObjectMoved, Scene, Object));
        Touch(w);
        return new ReparentObject(Scene, Object, oldParent, oldIndex);
    }

    public override string Describe(Workspace w) => $"move {w.Scene(Scene).Data.Get(Object)?.Name} under {(Parent.IsNone ? "the root" : w.Scene(Scene).Data.Get(Parent)?.Name)}";
    public override Value ToValue() => Obj(("op", S(Op)), ("scene", S(Scene)), ("object", Id(Object)), ("parent", Parent.IsNone ? Value.Null : Id(Parent)), ("index", Value.Of(Index)));
}

public sealed class AddComponent : SceneCommand
{
    public readonly ObjectId Object;
    public readonly ComponentData Component;
    public readonly int Index;
    public AddComponent(string scene, ObjectId obj, ComponentData component, int index = -1) : base(scene) { Object = obj; Component = component; Index = index; }
    public override string Op => "add";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var o = Need(Data(w), Object);
        if (string.IsNullOrEmpty(Component.Type)) throw new CommandError("a component needs a type");
        if (Component.Id.IsNone || Data(w).Contains(Component.Id) || w.UsesComponentId(Scene, Component.Id)) throw new CommandError($"component ID {Component.Id} is missing or in use");
        if (Component.Name != null && o.GetComponentNamed(Component.Type, Component.Name) != null)
            throw new CommandError($"{o.Name} already has a {Component.Type} named \"{Component.Name}\"");
        o.Components.Insert(Index < 0 || Index > o.Components.Count ? o.Components.Count : Index, Component.Clone());
        deltas.Add(new Delta(DeltaKind.ComponentAdded, Scene, Object, Component.Id));
        Touch(w);
        return new RemoveComponent(Scene, Object, Component.Id);
    }

    public override string Describe(Workspace w) => $"add {Component.Type} to {Data(w).Get(Object)?.Name}";
    public override Value ToValue() => Obj(("op", S(Op)), ("scene", S(Scene)), ("object", Id(Object)), ("component", Snapshot.ComponentToValue(Component)), ("index", Value.Of(Index)));
}

public sealed class RemoveComponent : SceneCommand
{
    public readonly ObjectId Object, Component;
    public RemoveComponent(string scene, ObjectId obj, ObjectId component) : base(scene) { Object = obj; Component = component; }
    public override string Op => "remove";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var o = Need(Data(w), Object);
        var c = NeedComponent(o, Component);
        int index = o.Components.IndexOf(c);
        o.Components.RemoveAt(index);
        deltas.Add(new Delta(DeltaKind.ComponentRemoved, Scene, Object, Component));
        Touch(w);
        return new AddComponent(Scene, Object, c, index);
    }

    public override string Describe(Workspace w)
    {
        var o = Data(w).Get(Object);
        return $"remove {o?.GetComponent(Component)?.Type ?? "component"} from {o?.Name}";
    }
    public override Value ToValue() => Obj(("op", S(Op)), ("scene", S(Scene)), ("object", Id(Object)), ("component", Id(Component)));
}

/// <summary>Sets a saved field, or clears it (value null: back to the code's default). The inverse puts a cleared field
/// back at its old position, so undo restores the file byte for byte.</summary>
public sealed class SetField : SceneCommand
{
    public readonly ObjectId Object, Component;
    public readonly string Field;
    public readonly Value NewValue;
    public readonly int Index;
    public SetField(string scene, ObjectId obj, ObjectId component, string field, Value value, int index = -1) : base(scene)
    { Object = obj; Component = component; Field = field; NewValue = value; Index = index; }
    public override string Op => "set";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var o = Need(Data(w), Object);
        var c = NeedComponent(o, Component);
        if (string.IsNullOrEmpty(Field) || Field.StartsWith('$')) throw new CommandError($"\"{Field}\" is not a field name");
        int oldIndex = c.IndexOf(Field);
        var old = c.Set(Field, NewValue, Index);
        if (!Value.Same(old, NewValue)) deltas.Add(new Delta(DeltaKind.FieldSet, Scene, Object, Component, Field, old, NewValue));
        Touch(w);
        return new SetField(Scene, Object, Component, Field, old, oldIndex);
    }

    public override string Describe(Workspace w)
    {
        var o = Data(w).Get(Object);
        return $"{(NewValue == null ? "clear" : "set")} {o?.Name}.{o?.GetComponent(Component)?.Type}.{Field}{(NewValue == null ? "" : " " + NewValue.ToJson())}";
    }
    public override Value ToValue() => Obj(("op", S(Op)), ("scene", S(Scene)), ("object", Id(Object)), ("component", Id(Component)), ("field", S(Field)),
        ("value", NewValue ?? Value.Null), ("index", Value.Of(Index)));
}

/// <summary>Several commands as one step: one undo, one feed entry. If one fails, the ones before it are undone and
/// nothing has changed.</summary>
public sealed class Group : Command
{
    public readonly string Label;
    public readonly List<Command> Commands;
    public Group(string label, List<Command> commands) { Label = label; Commands = commands; }
    public override string Op => "group";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var inverses = new List<Command>();
        var mine = new List<Delta>();
        try
        {
            foreach (var c in Commands) inverses.Add(c.Apply(w, mine));
        }
        catch
        {
            var discard = new List<Delta>();
            for (int i = inverses.Count - 1; i >= 0; i--) TakeBack(inverses[i], w, discard);
            throw;
        }
        deltas.AddRange(mine);
        inverses.Reverse();
        return new Group(Label, inverses);
    }

    /// <summary>One part of a group being dropped, taken back. One that can't be (its file is held by another program) is
    /// said, and the parts before it are still taken back.</summary>
    internal static void TakeBack(Command inverse, Workspace w, List<Delta> discard)
    {
        try { inverse.Apply(w, discard); }
        catch (CommandError e) { Log.Error($"\"{inverse.Describe(w)}\" couldn't be taken back: {e.Message}"); }
    }

    public override string Describe(Workspace w) => Label;
    public override Value ToValue() => Obj(("op", S(Op)), ("label", S(Label)), ("commands", Value.Array(Commands.Select(c => c.ToValue()))));
}
