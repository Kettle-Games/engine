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
            if (script == null && b is not DataComponent && RunsEachFrame(b.GetType())) script = t;
        }
        return script;
    }

    static readonly Dictionary<Type, bool> eachFrame = new();

    /// <summary>Whether a behaviour has its own Update, FixedUpdate or LateUpdate (found once per type).</summary>
    static bool RunsEachFrame(Type t)
    {
        lock (eachFrame)
        {
            if (eachFrame.TryGetValue(t, out bool m)) return m;
            const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
            for (var x = t; x != null && x != typeof(Behaviour) && !m; x = x.BaseType)
                m = x.GetMethod("Update", own, Type.EmptyTypes) != null || x.GetMethod("FixedUpdate", own, Type.EmptyTypes) != null
                    || x.GetMethod("LateUpdate", own, Type.EmptyTypes) != null;
            return eachFrame[t] = m;
        }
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
