using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Reflection;

namespace Kettle;

/// <summary>One authorable field of a component type: how a saved <see cref="Value"/> becomes the live field and back.
/// Conversion runs when objects are built and when commands land, never per frame.</summary>
public sealed class FieldBinding
{
    public readonly string Name;
    public readonly Type FieldType;
    public readonly bool StartupOnly;
    readonly FieldInfo field;

    internal FieldBinding(FieldInfo f)
    {
        field = f; Name = f.Name; FieldType = f.FieldType;
        StartupOnly = f.GetCustomAttribute<StartupOnlyAttribute>() != null;
        Hidden = f.IsDefined(typeof(HideInInspectorAttribute), false);
        Tooltip = f.GetCustomAttribute<TooltipAttribute>()?.tooltip;
        if (f.GetCustomAttribute<RangeAttribute>() is { } r) { Min = r.min; Max = r.max; }
        else if (f.GetCustomAttribute<MinAttribute>() is { } m) Min = m.min;
        var former = f.GetCustomAttributes<FormerlySerializedAsAttribute>().Select(a => a.oldName).ToArray();
        FormerNames = former.Length > 0 ? former : Array.Empty<string>();
    }

    /// <summary>From Unity's field attributes: [HideInInspector], [Tooltip], [Range]/[Min], [FormerlySerializedAs].</summary>
    public readonly bool Hidden;
    public readonly string Tooltip;
    public readonly float? Min, Max;
    public readonly string[] FormerNames;

    public static bool Supported(Type t) => Single(t) || ElementOf(t) is { } e && Single(e);

    /// <summary>A one-dimensional array or a List&lt;T&gt;'s element type (Unity saves both as lists), else null.</summary>
    internal static Type ElementOf(Type t) =>
        t.IsArray ? (t.GetArrayRank() == 1 ? t.GetElementType() : null)
        : t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>) ? t.GetGenericArguments()[0] : null;

    static bool Single(Type t) =>
        t == typeof(float) || t == typeof(double) || t == typeof(int) || t == typeof(long) || t == typeof(bool) || t == typeof(string)
        || t == typeof(Vector2) || t == typeof(Vector3) || t == typeof(Vector4) || t == typeof(Quaternion) || t == typeof(Color)
        || t == typeof(ObjectId) || t == typeof(LayerMask) || t.IsEnum || t == typeof(Entity) || typeof(Behaviour).IsAssignableFrom(t)
        || typeof(NamedAsset).IsAssignableFrom(t) && !t.IsAbstract;

    public Value Get(Behaviour b) => ToValue(field.GetValue(b), FieldType);

    /// <summary>Sets the live field from a saved value (null = the type's default, as the code declares it).</summary>
    public void Set(Behaviour b, Value v, object codeDefault) => field.SetValue(b, v == null ? Fresh(codeDefault) : FromValue(v, FieldType, b.scene, Name));

    // a list or array default is copied, so behaviours don't share the sample's
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "the list type is a field's own, which the behaviour's type keeps")]
    static object Fresh(object d) => d switch
    {
        Array a => a.Clone(),
        System.Collections.IList l => CopyList(l),
        _ => d,
    };

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "the list type is a field's own, which the behaviour's type keeps")]
    static System.Collections.IList CopyList(System.Collections.IList l)
    {
        var copy = (System.Collections.IList)Activator.CreateInstance(l.GetType())!;
        foreach (var x in l) copy.Add(x);
        return copy;
    }

    internal object Raw(Behaviour b) => field.GetValue(b);

    public static object FromValue(Value v, Type t, LiveScene scene, string name)
    {
        try
        {
            if (ElementOf(t) is { } element)
            {
                if (v.IsNull) return null;
                if (v.Kind != ValueKind.Array) throw new FormatException("expected a list");
                if (t.IsArray)
                {
                    var a = Array.CreateInstanceFromArrayType(t, v.Count);
                    for (int i = 0; i < v.Count; i++) a.SetValue(FromValue(v[i], element, scene, $"{name}[{i}]"), i);
                    return a;
                }
                var list = NewList(t);
                for (int i = 0; i < v.Count; i++) list.Add(FromValue(v[i], element, scene, $"{name}[{i}]"));
                return list;
            }
            if (t == typeof(float)) return (float)v.AsNumber;
            if (t == typeof(double)) return v.AsNumber;
            if (t == typeof(int)) return checked((int)v.AsNumber);
            if (t == typeof(long)) return checked((long)v.AsNumber);
            if (t == typeof(bool)) return v.AsBool;
            if (t == typeof(string)) return v.IsNull ? null : v.AsString;
            if (t == typeof(Vector2)) { Need(v, 2); return new Vector2(F(v[0]), F(v[1])); }
            if (t == typeof(Vector3)) { Need(v, 3); return new Vector3(F(v[0]), F(v[1]), F(v[2])); }
            if (t == typeof(Vector4)) { Need(v, 4); return new Vector4(F(v[0]), F(v[1]), F(v[2]), F(v[3])); }
            if (t == typeof(Quaternion)) { Need(v, 3); return Euler.ToQuaternion(new Vector3(F(v[0]), F(v[1]), F(v[2]))); }
            if (t == typeof(Color)) return Color.TryParse(v.AsString, out var c) ? c : throw new FormatException($"\"{v.AsString}\" isn't a colour (#RRGGBB)");
            if (t == typeof(ObjectId)) return ObjectId.Parse(v.AsString);
            if (t == typeof(LayerMask)) return new LayerMask(checked((int)(long)v.AsNumber));
            if (t.IsEnum) return Enum.Parse(t, v.AsString, ignoreCase: true);
            if (t == typeof(Entity)) return v.IsNull ? null : v.Kind == ValueKind.String ? scene?.runtime.Prefab(v.AsString) : scene?.Find(v.RefId);
            if (typeof(NamedAsset).IsAssignableFrom(t)) return v.IsNull ? null : MakeNamed(t, v.AsString);
            if (typeof(Behaviour).IsAssignableFrom(t))
            {
                if (v.IsNull) return null;
                var e = v.Kind == ValueKind.String ? scene?.runtime.Prefab(v.AsString) : scene?.Find(v.RefId);
                if (e == null) return null;
                foreach (var b in e.components) if (t.IsInstanceOfType(b)) return b;
                return null;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or OverflowException or ArgumentException or FormatException)
        {
            throw new FormatException($"{name}: {v.ToJson()} doesn't fit a {t.Name} ({e.Message})");
        }
        throw new FormatException($"{name}: fields of type {t.Name} aren't authorable yet");
    }

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "the list type is a field's own, which the behaviour's type keeps")]
    static System.Collections.IList NewList(Type t) => (System.Collections.IList)Activator.CreateInstance(t)!;

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "named asset types are made by the module that declares them, which keeps their constructors")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "as above")]
    static NamedAsset MakeNamed(Type t, string name)
    {
        var a = (NamedAsset)ScriptableObject.CreateInstance(t);
        a.assetName = name;
        a.name = name;
        return a;
    }

    public static Value ToValue(object o, Type t)
    {
        switch (o)
        {
            case null: return Value.Null;
            case float f: return Value.Of(Round(f));
            case double d: return Value.Of(d);
            case int i: return Value.Of(i);
            case long l: return Value.Of(l);
            case bool b: return Value.Of(b);
            case string s: return Value.Of(s);
            case Vector2 v: return Value.Vector(Round(v.X), Round(v.Y));
            case Vector3 v: return Value.Vector(Round(v.X), Round(v.Y), Round(v.Z));
            case Vector4 v: return Value.Vector(Round(v.X), Round(v.Y), Round(v.Z), Round(v.W));
            case Quaternion q: { var e = Euler.FromQuaternion(q); return Value.Vector(e.X, e.Y, e.Z); }
            case Color c: return Value.Of(c.ToString());
            case ObjectId id: return Value.Of(id.ToString());
            case LayerMask m: return Value.Of(m.value);
            case Enum en: return Value.Of(en.ToString());
            case Entity e: return e.scene?.PrefabPath(e) is { } prefab ? Value.Of(prefab) : Value.Ref(e.id, e.path);
            case Behaviour b: return b.entity.scene?.PrefabPath(b.entity) is { } held ? Value.Of(held) : Value.Ref(b.entity.id, b.entity.path);
            case NamedAsset n: return n.assetName == null ? Value.Null : Value.Of(n.assetName);
        }
        if (ElementOf(t) is { } element && o is System.Collections.IList items)
        {
            var values = new Value[items.Count];
            for (int i = 0; i < values.Length; i++) values[i] = ToValue(items[i], element);
            return Value.Array(values);
        }
        return Value.Of(o.ToString());
    }

    /// <summary>A float written back as its shortest decimal (0.1f reads 0.1, not 0.100000001).</summary>
    static double Round(float f) => double.Parse(f.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    static float F(Value v) => (float)v.AsNumber;
    static void Need(Value v, int n) { if (v.Kind != ValueKind.Array || v.Count != n) throw new FormatException($"expected {n} numbers"); }

    /// <summary>Whether a saved value and a live value mean the same (floats within 1e-4).</summary>
    public static bool Same(Value saved, Value live)
    {
        if (saved == null || live == null) return saved == live;
        if (saved.Kind == ValueKind.Number && live.Kind == ValueKind.Number) return Math.Abs(saved.AsNumber - live.AsNumber) <= 1e-4 * Math.Max(1, Math.Abs(saved.AsNumber));
        if (saved.Kind == ValueKind.Array && live.Kind == ValueKind.Array)
        {
            if (saved.Count != live.Count) return false;
            for (int i = 0; i < saved.Count; i++) if (!Same(saved[i], live[i])) return false;
            return true;
        }
        if (saved.IsRef && live.IsRef) return saved.RefId == live.RefId;
        if (saved.Kind == ValueKind.String && live.Kind == ValueKind.String) return string.Equals(saved.AsString, live.AsString, StringComparison.OrdinalIgnoreCase);
        return saved.Equals(live);
    }
}

/// <summary>A component type the live scenes can build: its CLR type, phase order and authorable fields.</summary>
public sealed class ComponentType
{
    public readonly string Name;
    public readonly Type Type;
    public readonly int Order;
    public readonly IReadOnlyList<FieldBinding> Fields;
    readonly Func<Behaviour> make;
    readonly Dictionary<string, object> defaults = new();

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "a behaviour's base classes are in the game or in Kettle, both rooted in the player build")]
    internal ComponentType(string name, [DynamicallyAccessedMembers(Members)] Type type, Func<Behaviour> make)
    {
        Name = name; Type = type; this.make = make;
        Order = type.GetCustomAttribute<OrderAttribute>()?.Order ?? 0;
        var fields = new List<FieldBinding>();
        foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            if (f.IsInitOnly || f.IsLiteral || f.GetCustomAttribute<LiveOnlyAttribute>() != null || f.IsNotSerialized || !FieldBinding.Supported(f.FieldType)) continue;
            fields.Add(new FieldBinding(f));
        }
        // Unity's [SerializeField]: private and protected fields saved too, the base classes' included
        for (var t = type; t != null && t != typeof(Behaviour); t = t.BaseType)
            foreach (var f in t.GetFields(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                if (!f.IsInitOnly && !f.IsNotSerialized && f.IsDefined(typeof(SerializeFieldAttribute), false) && FieldBinding.Supported(f.FieldType))
                    fields.Add(new FieldBinding(f));
        Fields = fields;
        // the code's defaults, for `clear` and for fields a file doesn't mention
        var sample = make();
        foreach (var f in fields) defaults[f.Name] = f.Raw(sample);
    }

    internal const DynamicallyAccessedMemberTypes Members = DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor;

    public Behaviour Create() => make();
    public FieldBinding Field(string name)
    {
        foreach (var f in Fields) if (f.Name == name) return f;
        foreach (var f in Fields) if (Array.IndexOf(f.FormerNames, name) >= 0) return f;   // [FormerlySerializedAs]
        return null;
    }
    public object Default(string field) => defaults.TryGetValue(field, out var d) ? d : null;
}

/// <summary>The component types a runtime knows, by saved type name. Types it doesn't know are kept as
/// <see cref="DataComponent"/>s, so their saved fields still read and write.</summary>
public sealed class ComponentTypes
{
    readonly Dictionary<string, ComponentType> byName = new();
    readonly Dictionary<Type, ComponentType> byType = new();

    public ComponentTypes() { Register<Transform>(); }

    public ComponentType Register<[DynamicallyAccessedMembers(ComponentType.Members)] T>() where T : Behaviour, new()
        => Add(new ComponentType(typeof(T).Name, typeof(T), static () => new T()));

    /// <summary>Registers every concrete behaviour type of an assembly (the editor; the player roots its own assembly
    /// so its types keep their fields ahead of time).</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "game assemblies are rooted in the player build")]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "game assemblies are rooted in the player build")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "game assemblies are rooted in the player build")]
    public int Register(Assembly assembly)
    {
        int n = 0;
        foreach (var t in assembly.GetTypes())
        {
            if (!typeof(Behaviour).IsAssignableFrom(t) || t.IsAbstract || t == typeof(DataComponent) || t.GetConstructor(Type.EmptyTypes) == null) continue;
            var type = t;
            Add(new ComponentType(t.Name, type, () => (Behaviour)Activator.CreateInstance(type)));
            n++;
        }
        return n;
    }

    /// <summary>Drops every type that came from <paramref name="assembly"/> (hot reload, before the new one).</summary>
    public void Forget(Assembly assembly)
    {
        foreach (var t in byType.Keys.Where(t => t.Assembly == assembly).ToList())
        {
            var c = byType[t];
            byType.Remove(t);
            if (byName.TryGetValue(c.Name, out var named) && named == c) byName.Remove(c.Name);
        }
    }

    ComponentType Add(ComponentType c)
    {
        byName[c.Name] = c;   // a newer registration (hot reload) replaces the older one
        byType[c.Type] = c;
        return c;
    }

    public ComponentType Get(string name) => byName.TryGetValue(name, out var c) ? c : null;
    public ComponentType Of(Type t) => byType.TryGetValue(t, out var c) ? c : null;
    public IEnumerable<ComponentType> All => byName.Values;
}

/// <summary>A component whose type isn't loaded (a module or script not present): its saved fields, kept live as
/// values so they still read, write and save.</summary>
public sealed class DataComponent : Behaviour
{
    public string typeName;
    public readonly List<KeyValuePair<string, Value>> fields = new();

    public Value Get(string field) { foreach (var f in fields) if (f.Key == field) return f.Value; return null; }

    public void Set(string field, Value v)
    {
        for (int i = 0; i < fields.Count; i++)
            if (fields[i].Key == field) { if (v == null) fields.RemoveAt(i); else fields[i] = new(field, v); return; }
        if (v != null) fields.Add(new(field, v));
    }
}
