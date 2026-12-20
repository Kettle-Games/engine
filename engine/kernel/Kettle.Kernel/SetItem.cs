namespace Kettle.Kernel;

/// <summary>Sets one item of a list field, or one member of that item: <c>set Props.ScatterField.instances[5].position
/// (1, 2, 3)</c>. For lists too long to send whole on every change (Bards' ScatterField has 17,736 trees): the command,
/// its log line and its undo carry the item alone, while the delta is the field's (old list, new list, the other items
/// shared), so the live game, History and the session see an ordinary field change.</summary>
public sealed class SetItem : SceneCommand
{
    public readonly ObjectId Object, Component;
    public readonly string Field, Member;
    public readonly int Item;
    public readonly Value NewValue;

    public SetItem(string scene, ObjectId obj, ObjectId component, string field, int item, string member, Value value) : base(scene)
    {
        Object = obj; Component = component; Field = field; Item = item; Member = member; NewValue = value;
    }

    public override string Op => "set item";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var o = Need(Data(w), Object);
        var c = NeedComponent(o, Component);
        var list = c.Get(Field) ?? throw new CommandError($"{o.Name}.{c.Type}.{Field} isn't set: no item {Item}");
        if (list.Kind != ValueKind.Array) throw new CommandError($"{o.Name}.{c.Type}.{Field} isn't a list");
        if (Item < 0 || Item >= list.Count) throw new CommandError($"{o.Name}.{c.Type}.{Field} has {list.Count} items: no item {Item}");
        if (NewValue == null) throw new CommandError("set item takes a value");
        var was = list[Item];
        Value oldPart, item;
        if (Member == null) { oldPart = was; item = NewValue; }
        else
        {
            if (was.Kind != ValueKind.Object) throw new CommandError($"item {Item} of {Field} has no members");
            int at = -1;
            for (int i = 0; i < was.Count; i++) if (was.KeyAt(i) == Member) { at = i; break; }
            if (at < 0) throw new CommandError($"item {Item} of {Field} has no {Member}");
            oldPart = was[at];
            var members = new KeyValuePair<string, Value>[was.Count];
            for (int i = 0; i < was.Count; i++) members[i] = new(was.KeyAt(i), i == at ? NewValue : was[i]);
            item = Value.Object(members);
        }
        var items = new Value[list.Count];
        for (int i = 0; i < items.Length; i++) items[i] = i == Item ? item : list[i];
        var now = Value.Array(items);
        c.Set(Field, now);
        if (!Value.Same(oldPart, NewValue)) deltas.Add(new Delta(DeltaKind.FieldSet, Scene, Object, Component, Field, list, now));
        Touch(w);
        return new SetItem(Scene, Object, Component, Field, Item, Member, oldPart);
    }

    public override string Describe(Workspace w)
    {
        var o = Data(w).Get(Object);
        return $"set {o?.Name}.{o?.GetComponent(Component)?.Type}.{Field}[{Item}]{(Member == null ? "" : "." + Member)} {NewValue?.ToJson()}";
    }

    public override Value ToValue() => Obj(("op", S(Op)), ("scene", S(Scene)), ("object", Id(Object)), ("component", Id(Component)), ("field", S(Field)),
        ("item", Value.Of(Item)), ("member", Member == null ? Value.Null : S(Member)), ("value", NewValue ?? Value.Null));

    internal static SetItem FromValue(string scene, Value v, ObjectId obj, ObjectId component) => new(scene, obj, component, v.Get("field").AsString,
        (int)v.Get("item").AsNumber, v.Get("member") is { Kind: ValueKind.String } m ? m.AsString : null, v.Get("value") is { IsNull: false } x ? x : null);
}
