using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Reflection;

namespace Kettle;

/// <summary>
/// Unity's Instantiate on a live object: the object and its children made again with the same names, layers,
/// switches and behaviours, then each behaviour's saved state copied over, then Awake and OnEnable for all of them.
/// What a behaviour's state is follows Unity's serialisation: public fields and [SerializeField] ones (arrays, lists and
/// [Serializable] classes copied, not shared). Kettle's own components also copy their public settable properties
/// (what an inspector shows) and may copy more in <see cref="Behaviour.CopiedFrom"/>. References to objects and
/// behaviours inside the copied tree point into the copy; references outside it are kept.
/// </summary>
static class Cloning
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    sealed record Copied(FieldInfo[] Fields, PropertyInfo[] Properties);
    // weak: a script's type kept here would keep its whole assembly after a reload
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, Copied> plans = new();
    static Cloning() => ScriptHandlers.Cache(plans.Clear);
    static readonly Lock gate = new();
    static readonly MethodInfo memberwiseClone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;
    static readonly HashSet<string> skipped = new(StringComparer.Ordinal) {
        "material", "materials", "mesh", "enabled", "name", "hideFlags", "tag", "custom",
        // where a transform is, which the copy decides for itself; and what's live rather than set up
        "parent", "position", "rotation", "eulerAngles", "localEulerAngles", "forward", "up", "right", "hasChanged",
        "velocity", "angularVelocity", "linearVelocity", "time", "timeSamples", "isPlaying",
    };

    internal static Entity Clone(LiveScene scene, Entity source, Entity parent, bool worldStays, Vector3? position, Quaternion rotation)
    {
        var map = new Dictionary<Object, Object>();
        var made = new List<Entity>();
        var root = Make(scene, source, parent, map, made);
        root.name = source.name + "(Clone)";

        // every behaviour's state, once every copy exists so references can point into it
        foreach (var (from, to) in map)
            if (from is Behaviour a && to is Behaviour b) CopyState(a, b, map);

        // where the copy stands
        var t = root.transform;
        var st = source.transform;
        if (position is { } p)
        {
            t.position = p;
            t.rotation = rotation;
        }
        else if (parent == null || worldStays)
        {
            t.position = st.position;
            t.rotation = st.rotation;
        }

        scene.Wake(made);
        return root;
    }

    static Entity Make(LiveScene scene, Entity source, Entity parent, Dictionary<Object, Object> map, List<Entity> made)
    {
        var e = scene.Adopt(source.name, parent, source.activeSelf, source.layer);
        map[source] = e;
        made.Add(e);
        foreach (var c in source.components)
        {
            if (c.destroyed) continue;
            Behaviour copy;
            if (c is DataComponent d)
            {
                var dc = new DataComponent { typeName = d.typeName };
                dc.fields.AddRange(d.fields);
                copy = dc;
            }
            else copy = New(c);
            copy.type = c.type;
            copy.SetEnabledQuietly(c.enabled);
            map[c] = scene.AddBehaviour(e, copy, ObjectId.New(), c.componentName, null, lifecycle: false);
        }
        foreach (var child in source.children)
            if (!child.destroyed) Make(scene, child, e, map, made);
        return e;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "behaviour types are rooted with their constructors (ComponentType.Members)")]
    static Behaviour New(Behaviour c) => c.type?.Create() ?? (Behaviour)Activator.CreateInstance(c.GetType(), nonPublic: true)!;

    static void CopyState(Behaviour from, Behaviour to, Dictionary<Object, Object> map)
    {
        if (from.GetType() != to.GetType()) return;
        var (fields, properties) = Plan(from.GetType());
        foreach (var f in fields)
            f.SetValue(to, CopyValue(f.GetValue(from), map, 0));
        foreach (var p in properties)
        {
            try { p.SetValue(to, CopyValue(p.GetValue(from), map, 0)); }
            catch (TargetInvocationException) { }   // a setter that needs the object awake: skipped
        }
        to.CopiedFrom(from, map);
    }

    /// <summary>What's copied for a type: its serialised fields, and for Kettle's own components their public settable
    /// properties, from the type up to <see cref="Behaviour"/>.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "behaviour types keep their fields (ComponentType.Members); properties of Kettle's own are kept by the module")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "as above, for the base classes")]
    static Copied Plan(Type type)
    {
        lock (gate)
        {
            if (plans.TryGetValue(type, out var plan)) return plan;
            var fields = new List<FieldInfo>();
            var properties = new List<PropertyInfo>();
            for (var t = type; t != null && t != typeof(Behaviour) && t != typeof(Object); t = t.BaseType)
            {
                foreach (var f in t.GetFields(Instance))
                    if (Serialised(f)) fields.Add(f);
                if (!IsKettle(t) || t == typeof(Transform)) continue;
                foreach (var p in t.GetProperties(Instance))
                    if (p.GetMethod is { IsPublic: true } && p.SetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0
                        && !skipped.Contains(p.Name) && !p.GetMethod.IsStatic)
                        properties.Add(p);
            }
            plan = new Copied(fields.ToArray(), properties.ToArray());
            plans.AddOrUpdate(type, plan);
            return plan;
        }
    }

    /// <summary>One of the engine's own assemblies (runtime/ and modules/ mark themselves), not a game's.</summary>
    static bool IsKettle(Type t)
    {
        foreach (var m in t.Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
            if (m.Key == "Kettle.Engine") return true;
        return false;
    }

    static bool Serialised(FieldInfo f) =>
        !f.IsInitOnly && !f.IsLiteral && !SaveFlags.NotSaved(f) && !f.IsDefined(typeof(LiveOnlyAttribute), false)
        && !f.Name.Contains('<')   // auto-property backing fields: their property says
        && (f.IsPublic || f.IsDefined(typeof(SerializeFieldAttribute), false));

    /// <summary>A value as the copy should hold it.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "lists and serialisable classes copied are the game's own types, rooted in its build")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "as above")]
    internal static object CopyValue(object v, Dictionary<Object, Object> map, int depth)
    {
        switch (v)
        {
            case null: return null;
            case string: return v;
            case Object o: return map.TryGetValue(o, out var mine) ? mine : o;   // inside the copy, or shared (assets, objects outside)
            case AnimationCurve c: return new AnimationCurve(c.keys);
            case Gradient g: { var copy = new Gradient { mode = g.mode }; copy.SetKeys(g.colorKeys, g.alphaKeys); return copy; }
        }
        var t = v.GetType();
        if (t.IsPrimitive || t.IsEnum || depth > 8) return v;
        if (v is Array a)
        {
            var copy = (Array)a.Clone();
            var element = t.GetElementType()!;
            if (!element.IsPrimitive && !element.IsEnum && a.Rank == 1)
                for (int i = 0; i < copy.Length; i++) copy.SetValue(CopyValue(a.GetValue(i), map, depth + 1), i);
            return copy;
        }
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
        {
            var list = (IList)Activator.CreateInstance(t, ((ICollection)v).Count)!;
            foreach (var item in (IList)v) list.Add(CopyValue(item, map, depth + 1));
            return list;
        }
        if (t.IsValueType || !SaveFlags.Serializable(t) || typeof(Delegate).IsAssignableFrom(t)) return v;
        // a [Serializable] class: a copy of its own, its serialised fields copied in turn
        var clone = memberwiseClone.Invoke(v, null)!;
        for (var bt = t; bt != null && bt != typeof(object); bt = bt.BaseType)
            foreach (var f in bt.GetFields(Instance))
                if (Serialised(f)) f.SetValue(clone, CopyValue(f.GetValue(v), map, depth + 1));
        return clone;
    }
}
