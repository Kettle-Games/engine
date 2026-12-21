using System.Numerics;

namespace Kettle.Kernel;

/// <summary>Reading the running game by id, for shells (docs/Shells.md): what's there, where it is, and its components'
/// values, without handing out the runtime's objects. Everything is about the active scene's running copy (the one
/// <see cref="Active"/> gives, held while stopped). Nothing here allocates, except <see cref="Read"/> (a value) and
/// <see cref="StartFields"/> (filling the caller's list).</summary>
public sealed partial class LiveBridge
{
    Entity LiveOf(ObjectId id) => Active?.Find(id) is { destroyed: false } e ? e : null;

    Behaviour LiveOf(ObjectId obj, ObjectId comp) =>
        LiveOf(obj)?.GetComponent(comp) is { isDestroyed: false } b ? b : null;

    /// <summary>The active scene's running copy as a key, null when there's none: the same object for as long as one run
    /// (and the scene held after it) lasts, a new one for the next. Compare by reference to tell a new run.</summary>
    public object RunKey => Active;

    /// <summary>The name of the object whose script made the one <see cref="LiveObject"/> last read (the inspector's
    /// "by Bard"); null when that isn't known.</summary>
    public string LiveObjectSpawnedByName => LiveObjectSpawnedBy?.entity?.name;

    /// <summary>Whether the running game has this object (and it isn't destroyed).</summary>
    public bool Exists(ObjectId id) => LiveOf(id) != null;

    /// <summary>The running object's name (null when it isn't running).</summary>
    public string Name(ObjectId id) => LiveOf(id)?.name;

    /// <summary>Whether the game made it (it isn't one of the scene's own).</summary>
    public bool Spawned(ObjectId id) => LiveOf(id)?.spawned == true;

    /// <summary>Where the running object is, as the game has it now.</summary>
    public bool TryWorld(ObjectId id, out Matrix4x4 world)
    {
        world = Matrix4x4.Identity;
        if (LiveOf(id)?.transform is not { } t) return false;
        world = t.localToWorldMatrix;
        return true;
    }

    /// <summary>Its parent's place (identity at the root).</summary>
    public bool TryParentWorld(ObjectId id, out Matrix4x4 world)
    {
        world = Matrix4x4.Identity;
        if (LiveOf(id) is not { } e) return false;
        if (e.parent?.transform is { } t) world = t.localToWorldMatrix;
        return true;
    }

    /// <summary>Its own rotation (degrees) and scale, as the game has them now.</summary>
    public bool TryLocal(ObjectId id, out Vector3 euler, out Vector3 scale)
    {
        euler = Vector3.Zero; scale = Vector3.One;
        if (LiveOf(id)?.transform is not { } t) return false;
        euler = t.localEulerAngles; scale = t.localScale;
        return true;
    }

    /// <summary>Whether the running object has this component (by the scene's component id).</summary>
    public bool HasComponent(ObjectId obj, ObjectId comp) => LiveOf(obj, comp) != null;

    /// <summary>Whether the running object has a component of this type, or of a type built on it ("Camera").</summary>
    public bool Has(ObjectId obj, string type)
    {
        if (LiveOf(obj) is not { } e) return false;
        foreach (var b in e.components)
        {
            if (b.isDestroyed) continue;
            if (b.TypeName == type) return true;   // its own name (a data component's is the scene's type)
            for (var t = b.GetType(); t != null && t != typeof(Behaviour); t = t.BaseType)
                if (t.Name == type) return true;
        }
        return false;
    }

    /// <summary>Every running object with a component of this type (or one built on it), into <paramref name="into"/>
    /// (cleared first), in the order the game holds them.</summary>
    public void ObjectsWith(string type, List<ObjectId> into)
    {
        into.Clear();
        if (Active is not { } live) return;
        foreach (var e in live.Entities) if (!e.destroyed && Has(e.id, type)) into.Add(e.id);
    }

    /// <summary>What the game spawned that isn't the scene's own, top ones only (a spawned object's spawned children go
    /// with it), into <paramref name="into"/> (cleared first), in the order the game holds them. Allocates nothing.</summary>
    public void SpawnedTop(List<ObjectId> into)
    {
        into.Clear();
        if (Active is not { } live) return;
        var scene = Kernel.Scene;
        if (live.Entities is Dictionary<ObjectId, Entity>.ValueCollection all)
        {
            foreach (var e in all) if (Top(e, scene)) into.Add(e.id);   // the struct enumerator: no boxing
        }
        else foreach (var e in live.Entities) if (Top(e, scene)) into.Add(e.id);
    }

    static bool Top(Entity e, SceneData scene) =>
        e.spawned && !e.destroyed && !scene.Contains(e.id) && (e.parent == null || !e.parent.spawned || scene.Contains(e.parent.id));

    /// <summary>The running object's parent (<see cref="ObjectId.None"/> at the root or when it isn't running).</summary>
    public ObjectId Parent(ObjectId id) => LiveOf(id)?.parent is { } p ? p.id : ObjectId.None;

    /// <summary>A copy of the scene's object with some of its fields replaced (an inspector's view of the running game:
    /// the values the game has now), each by its component's id and its name. Null when the scene doesn't have it.
    /// Makes a copy each call.</summary>
    public ObjectData CopyWith(ObjectId id, IEnumerable<((ObjectId comp, string field) at, Value value)> values)
    {
        if (Kernel.ActiveScene == null || !Kernel.Scene.Contains(id)) return null;
        var o = Kernel.Scene.Get(id);
        var copy = new ObjectData { Id = o.Id, Name = o.Name, Parent = o.Parent, Active = o.Active };
        copy.Extra.AddRange(o.Extra);
        foreach (var c in o.Components)
        {
            var cc = c.Clone();
            foreach (var ((comp, field), v) in values)
                if (comp == c.Id && v != null) cc.Set(field, v);
            copy.Components.Add(cc);
        }
        return copy;
    }

    /// <summary>A field a component type shows on its card: its name, whether it is a switch (a bool), its tooltip and
    /// its designer range ([Range], both ends or neither).</summary>
    public readonly record struct TypeField(string Name, bool Switch, string Tooltip, float? Min, float? Max);

    /// <summary>The fields a component type shows, in the code's order (not hidden ones, not the on switch), into
    /// <paramref name="into"/> (cleared first); false when the game doesn't know the type.</summary>
    public bool FieldsOf(string type, List<TypeField> into)
    {
        into.Clear();
        if (Types.Get(type) is not { } t) return false;
        foreach (var b in t.Fields)
            if (!b.Hidden && b.Name != LiveScene.EnabledKey)
                into.Add(new TypeField(b.Name, b.FieldType == typeof(bool), b.Tooltip, b.Min, b.Max));
        return true;
    }

    /// <summary>The box around what the running object draws (its first component that knows one: a renderer, through
    /// <see cref="ILocalBounds"/>), in its own space; false when nothing on it draws yet, or with
    /// <paramref name="enabledOnly"/> when that component is off. Allocates nothing.</summary>
    public bool TryLocalBounds(ObjectId id, bool enabledOnly, out Vector3 center, out Vector3 size)
    {
        center = size = Vector3.Zero;
        if (LiveOf(id) is not { } e) return false;
        foreach (var b in e.components)
        {
            if (b.isDestroyed || b is not ILocalBounds lb) continue;
            if (enabledOnly && !b.enabled) return false;
            if (!lb.TryLocalBounds(out var local)) return false;
            center = local.center; size = local.size;
            return true;
        }
        return false;
    }

    /// <summary>The running object's children that the game spawned (not the scene's own, not destroyed), into
    /// <paramref name="into"/> (cleared first), in order. Allocates nothing.</summary>
    public void SpawnedChildren(ObjectId id, List<ObjectId> into)
    {
        into.Clear();
        if (LiveOf(id) is not { } e) return;
        var scene = Kernel.Scene;
        foreach (var c in e.children) if (c.spawned && !c.destroyed && !scene.Contains(c.id)) into.Add(c.id);
    }

    /// <summary>The running object's path from its root ("Root/Child"; null when it isn't running). Makes a string.</summary>
    public string Path(ObjectId id) => LiveOf(id)?.path;

    /// <summary>Whether the running object is switched on itself (its parents aside).</summary>
    public bool ActiveSelf(ObjectId id) => LiveOf(id)?.activeSelf == true;

    /// <summary>A field that reads as its own plain type (a float, int, switch, vector, quaternion or colour) as four
    /// floats, with no boxing: for telling cheaply whether it moved. False for anything else (then use <see cref="Read"/>).</summary>
    public bool TryRaw(ObjectId obj, ObjectId comp, string field, out Vector4 raw)
    {
        raw = default;
        if (LiveOf(obj, comp) is not { } b || b is DataComponent || b.componentType is not { } type || FieldOf(type, field) is not { } f) return false;
        var t = f.FieldType;
        if (t == typeof(float)) { f.TryRead(b, out float v); raw = new Vector4(v, 0, 0, 0); }
        else if (t == typeof(int)) { f.TryRead(b, out int v); raw = new Vector4(BitConverter.Int32BitsToSingle(v), 0, 0, 0); }
        else if (t == typeof(bool)) { f.TryRead(b, out bool v); raw = new Vector4(v ? 1 : 0, 0, 0, 0); }
        else if (t == typeof(Vector2)) { f.TryRead(b, out Vector2 v); raw = new Vector4(v, 0, 0); }
        else if (t == typeof(Vector3)) { f.TryRead(b, out Vector3 v); raw = new Vector4(v, 0); }
        else if (t == typeof(Vector4)) f.TryRead(b, out raw);
        else if (t == typeof(Quaternion)) { f.TryRead(b, out Quaternion v); raw = new Vector4(v.X, v.Y, v.Z, v.W); }
        else if (t == typeof(Color)) { f.TryRead(b, out Color v); raw = new Vector4(v.r, v.g, v.b, v.a); }
        else return false;
        return true;
    }

    /// <summary>A type's field by name, by index (ComponentType.Field's foreach over the list boxes its enumerator).</summary>
    static FieldBinding FieldOf(ComponentType type, string name)
    {
        var fields = type.Fields;
        for (int i = 0; i < fields.Count; i++) if (fields[i].Name == name) return fields[i];
        return type.Field(name);   // a former name ([FormerlySerializedAs])
    }

    /// <summary>A component's field as the running game has it now (null: no such component or field).</summary>
    public Value Read(ObjectId obj, ObjectId comp, string field)
    {
        if (Active is not { } live || LiveOf(obj, comp) is not { } b) return null;
        try { return live.Read(b, field); } catch (KeyNotFoundException) { return null; }
    }

    /// <summary>A running component's authorable fields, each with the code's default (null when the code has none or
    /// it's a data component's), into <paramref name="into"/> (cleared first). Not the Transform's (the shell knows
    /// those) and not the enabled switch. False when the object or component isn't running.</summary>
    public bool StartFields(ObjectId obj, ObjectId comp, List<(string name, Value code)> into)
    {
        into.Clear();
        if (LiveOf(obj, comp) is not { } b) return false;
        if (b is DataComponent d)
        {
            foreach (var (name, _) in d.fields) if (name != LiveScene.EnabledKey) into.Add((name, null));
            return true;
        }
        if (b.componentType is not { } type) return true;
        foreach (var f in type.Fields)
        {
            if (f.Hidden || f.Name == LiveScene.EnabledKey) continue;
            into.Add((f.Name, DefaultOf(type, f)));
        }
        return true;
    }

    /// <summary>The code's default for a component type's field, as a value (null: none, or not one a value holds).</summary>
    public Value DefaultOf(string type, string field) =>
        Types.Get(type) is { } t && t.Field(field) is { } f ? DefaultOf(t, f) : null;

    static Value DefaultOf(ComponentType type, FieldBinding f)
    {
        try { return FieldBinding.ToValue(type.Default(f.Name), f.FieldType); }
        catch (Exception e) when (e is InvalidCastException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>Two values the same as the game would hold them (a file's 0/1 and a switch, number widths, Unity's
    /// spellings): <see cref="FieldBinding.Same"/>.</summary>
    public static bool SameAsHeld(Value a, Value b) => FieldBinding.Same(a, b);

    static readonly System.Reflection.Assembly EngineAssembly = typeof(Behaviour).Assembly;

    /// <summary>Whether a component type's field comes from one of the engine's own base classes (a renderer's sorting
    /// layers) rather than the type itself (a game script's own base classes count as its own).
    /// <paramref name="engine"/>: the other engine assemblies that hold base classes (the renderer's).</summary>
    public bool FromEngine(string type, string field, ReadOnlySpan<System.Reflection.Assembly> engine)
    {
        if (Types.Get(type)?.Type is not { } t) return false;
        var members = t.GetMember(field, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        if (members.Length == 0 || members[0].DeclaringType is not { } declaring || declaring == t) return false;
        if (declaring.Assembly == EngineAssembly) return true;
        foreach (var a in engine) if (declaring.Assembly == a) return true;
        return false;
    }

    /// <summary>What moves a running object's place: "Physics" (a rigidbody or character controller), "Animator", else
    /// the first script that runs each frame (its type name), else null.</summary>
    public string MovedBy(ObjectId id)
    {
        if (LiveOf(id) is not { } e) return null;
        string script = null;
        foreach (var b in e.components)
        {
            if (b.isDestroyed) continue;
            string t = b.TypeName;
            if (t is "Rigidbody" or "Rigidbody2D" or "CharacterController") return "Physics";
            if (t == "Animator") return "Animator";
            if (script == null && b is not DataComponent && b.componentType is { RunsEachFrame: true }) script = t;   // the runtime's per-type flag (a static cache by Type would keep unloaded scripts alive)
        }
        return script;
    }

    /// <summary>Whether this field was changed for this run only (a <c>now</c> edit).</summary>
    public bool EditedForNow(ObjectId obj, ObjectId comp, string field) => Active is { } live && NowEdits.Has(live, obj, comp, field);

    /// <summary>A running component's field as the game's own object (a list of a game's data classes, say), to hand to
    /// something that reads game data, like <c>SceneRenderer.LookOf</c>; null when it isn't running. Not for changing.</summary>
    public object FieldObject(ObjectId obj, ObjectId comp, string field)
    {
        if (LiveOf(obj, comp) is not { } b) return null;
        var f = b.GetType().GetField(field, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        try { return f?.GetValue(b); }
        catch (Exception e) when (e is FieldAccessException or System.Reflection.TargetInvocationException) { return null; }
    }
}
