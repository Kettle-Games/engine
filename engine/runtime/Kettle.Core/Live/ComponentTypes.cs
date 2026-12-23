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
        Choices = f.GetCustomAttribute<ChoicesAttribute>()?.choices;
        if (f.GetCustomAttribute<RangeAttribute>() is { } r) { Min = r.min; Max = r.max; }
        else if (f.GetCustomAttribute<MinAttribute>() is { } m) Min = m.min;
        var former = f.GetCustomAttributes<FormerlySerializedAsAttribute>().Select(a => a.oldName).ToArray();
        FormerNames = former.Length > 0 ? former : Array.Empty<string>();
    }

    /// <summary>From Unity's field attributes: [HideInInspector], [Tooltip], [Range]/[Min], [FormerlySerializedAs].</summary>
    public readonly bool Hidden;
    public readonly string Tooltip;
    public readonly float? Min, Max;
    /// <summary>The words a string field takes ([Choices]), or null for any.</summary>
    public readonly string[] Choices;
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
        || typeof(NamedAsset).IsAssignableFrom(t) && !t.IsAbstract
        || IsAsset(t) || IsSerializable(t);

    /// <summary>An asset a field can name by its path in the project: a picture, a sprite, or data (a ScriptableObject,
    /// which may be abstract: its file names the concrete type).</summary>
    internal static bool IsAsset(Type t) =>
        typeof(Texture).IsAssignableFrom(t) || t == typeof(Sprite)
        || typeof(ScriptableObject).IsAssignableFrom(t) && !typeof(NamedAsset).IsAssignableFrom(t)
        || ModuleAsset(t);

    static bool ModuleAsset(Type t)
    {
        foreach (var a in Runtime.AssetTypes) if (a.IsAssignableFrom(t)) return true;   // a loop: no closure for each value
        return false;
    }

    /// <summary>A game's own [Serializable] class or struct, saved as an object of its fields (Unity's nested data).</summary>
    internal static bool IsSerializable(Type t)
    {
        // asked for every element of a saved list (17k scatter instances in Bards' Overworld), and the attribute test
        // allocates ahead of time: so it's asked once per type
        lock (plainFields)
        {
            if (serializable.TryGetValue(t, out bool known)) return known;
            return serializable[t] = !t.IsPrimitive && !t.IsEnum && t != typeof(string) && !t.IsArray && !t.IsGenericType
                && !typeof(Object).IsAssignableFrom(t) && !typeof(Delegate).IsAssignableFrom(t) && t.IsDefined(typeof(SerializableAttribute), false);
        }
    }

    static readonly Dictionary<Type, bool> serializable = new();

    static readonly Dictionary<Type, FieldBinding[]> plainFields = new();

    /// <summary>Drops the saved-field lists of an assembly's types (hot reload: the old assembly can then unload; null:
    /// every collectible assembly's, when a runtime is done).</summary>
    internal static void Forget(Assembly assembly)
    {
        lock (plainFields)
        {
            foreach (var t in plainFields.Keys.Where(t => From(t, assembly)).ToList()) plainFields.Remove(t);
            foreach (var t in serializable.Keys.Where(t => From(t, assembly)).ToList()) serializable.Remove(t);
        }
    }

    /// <summary>Whether a type is the assembly's (null: any collectible one's, i.e. game scripts loaded for hot reload)
    /// or made from one of its (a List of one, an array of one).</summary>
    static bool From(Type t, Assembly assembly) => (assembly == null ? t.Assembly.IsCollectible : t.Assembly == assembly)
        || (t.HasElementType && From(t.GetElementType()!, assembly))
        || (t.IsGenericType && t.GetGenericArguments().Any(a => From(a, assembly)));

    /// <summary>The saved fields of a [Serializable] type or a data asset, as Unity saves them: public fields and
    /// [SerializeField] ones, base classes' included, of types Kettle can save.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "saved types are the game's, rooted in the player build")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "as above")]
    internal static FieldBinding[] FieldsOf(Type type)
    {
        lock (plainFields)
        {
            if (plainFields.TryGetValue(type, out var known)) return known;
            plainFields[type] = [];   // a type that holds itself ends here
            var list = new List<FieldBinding>();
            for (var t = type; t != null && t != typeof(object) && t != typeof(ScriptableObject) && t != typeof(Object) && t != typeof(ValueType); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (f.IsInitOnly || f.IsLiteral || SaveFlags.NotSaved(f) || f.GetCustomAttribute<LiveOnlyAttribute>() != null) continue;
                    if (!f.IsPublic && !f.IsDefined(typeof(SerializeFieldAttribute), false)) continue;
                    if (!Supported(f.FieldType)) continue;
                    list.Add(new FieldBinding(f));
                }
            return plainFields[type] = list.ToArray();
        }
    }

    public Value Get(Behaviour b) => ToValue(field.GetValue(b), FieldType);

    /// <summary>Reads the live field as <typeparamref name="T"/> (the field's own type) without boxing or making a
    /// <see cref="Value"/>: for a view that reads a running field many times a second and redraws only when it
    /// changed. False (and default) when <typeparamref name="T"/> isn't the field's type. Where code can be made at
    /// run time (the editor) the read is a small compiled getter, made on the first read; ahead of time (a player) it
    /// goes through reflection, which boxes a struct.</summary>
    public bool TryRead<T>(object target, out T value)
    {
        if (typeof(T) != FieldType || target == null) { value = default; return false; }
        if (reader is not Func<object, T> read) reader = read = MakeReader<T>();
        value = read(target);
        return true;
    }

    Delegate reader;

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "only where dynamic code is supported; else reflection")]
    Func<object, T> MakeReader<T>()
    {
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported) return t => (T)field.GetValue(t);
        // anonymously hosted, so it can read a hot-reloaded (collectible) script's private fields
        var m = new System.Reflection.Emit.DynamicMethod("read " + Name, typeof(T), [typeof(object)], restrictedSkipVisibility: true);
        var il = m.GetILGenerator();
        il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
        il.Emit(field.DeclaringType!.IsValueType ? System.Reflection.Emit.OpCodes.Unbox : System.Reflection.Emit.OpCodes.Castclass, field.DeclaringType);
        il.Emit(System.Reflection.Emit.OpCodes.Ldfld, field);
        il.Emit(System.Reflection.Emit.OpCodes.Ret);
        return m.CreateDelegate<Func<object, T>>();
    }

    /// <summary>Sets the live field from a saved value (null = the type's default, as the code declares it).</summary>
    public void Set(Behaviour b, Value v, object codeDefault) => field.SetValue(b, v == null ? Fresh(codeDefault) : FromValue(v, FieldType, b.scene, Name));

    /// <summary>The field of a data asset or a [Serializable] value (no scene: assets are found in the current runtime).</summary>
    internal void SetOn(object target, Value v) => field.SetValue(target, FromValue(v, FieldType, null, Name));
    /// <summary>The field's value itself, not as a Value.</summary>
    internal object Raw(object target) => field.GetValue(target);
    internal Value GetFrom(object target, int depth) => ToValue(field.GetValue(target), FieldType, depth);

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

    public static object FromValue(Value v, Type t, LiveScene scene, string name) => FromValue(v, t, scene, name, -1);

    // index ≥ 0: the value is name[index] of a list (its name is only made for a message)
    static object FromValue(Value v, Type t, LiveScene scene, string name, int index)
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
                    for (int i = 0; i < v.Count; i++) a.SetValue(FromValue(v[i], element, scene, name, i), i);
                    return a;
                }
                var list = NewList(t);
                for (int i = 0; i < v.Count; i++) list.Add(FromValue(v[i], element, scene, name, i));
                return list;
            }
            if (t == typeof(float)) return (float)v.AsNumber;
            if (t == typeof(double)) return v.AsNumber;
            if (t == typeof(int)) return checked((int)v.AsNumber);
            if (t == typeof(long)) return checked((long)v.AsNumber);
            if (t == typeof(bool)) return v.Kind == ValueKind.Number ? v.AsNumber != 0 : v.AsBool;   // Unity saves 0 / 1
            if (t == typeof(string)) return v.IsNull ? null : v.AsString;
            if (t == typeof(Vector2)) { Need(v, 2); return new Vector2(F(v[0]), F(v[1])); }
            if (t == typeof(Vector3)) { Need(v, 3); return new Vector3(F(v[0]), F(v[1]), F(v[2])); }
            if (t == typeof(Vector4)) { Need(v, 4); return new Vector4(F(v[0]), F(v[1]), F(v[2]), F(v[3])); }
            if (t == typeof(Quaternion))
            {
                // Kettle saves a turn as Euler degrees; four numbers are a quaternion's own (x, y, z, w), as Unity's are
                if (v.Count == 4) return Quaternion.Normalize(new Quaternion(F(v[0]), F(v[1]), F(v[2]), F(v[3])));
                Need(v, 3); return Euler.ToQuaternion(new Vector3(F(v[0]), F(v[1]), F(v[2])));
            }
            if (t == typeof(Color)) return Color.TryParse(v.AsString, out var c) ? c : throw new FormatException($"\"{v.AsString}\" isn't a colour (#RRGGBB)");
            if (t == typeof(ObjectId)) return ObjectId.Parse(v.AsString);
            if (t == typeof(LayerMask)) return new LayerMask(checked((int)(long)v.AsNumber));
            if (t.IsEnum) return v.Kind == ValueKind.Number ? Enum.ToObject(t, (long)v.AsNumber) : Enum.Parse(t, v.AsString, ignoreCase: true);
            // a prefab's path: from a data asset too, which has no scene of its own (Unity's ScriptableObject naming a prefab)
            Entity PrefabNamed(string path) => (scene?.runtime ?? Runtime.loading ?? Runtime.Current)?.Prefab(path);
            if (t == typeof(Entity)) return v.IsNull ? null : v.Kind == ValueKind.String ? PrefabNamed(v.AsString) : scene?.Find(v.RefId);
            if (typeof(NamedAsset).IsAssignableFrom(t)) return v.IsNull ? null : MakeNamed(t, v.AsString);
            if (IsAsset(t))
            {
                if (v.IsNull || v.Kind == ValueKind.String && v.AsString.Length == 0) return null;
                var runtime = scene?.runtime ?? Runtime.loading ?? Runtime.Current;
                return runtime?.Asset(v.AsString, t);
            }
            if (IsSerializable(t)) return v.IsNull ? null : MakeSerializable(v, t, name);
            if (typeof(Behaviour).IsAssignableFrom(t))
            {
                if (v.IsNull) return null;
                var e = v.Kind == ValueKind.String ? PrefabNamed(v.AsString) : scene?.Find(v.RefId);
                if (e == null) return null;
                foreach (var b in e.components) if (t.IsInstanceOfType(b)) return b;
                return null;
            }
        }
        catch (Exception e)   // a game's own type made here runs its constructor, so anything can come
        {
            var why = e is TargetInvocationException { InnerException: { } inner } ? inner : e;
            throw new FormatException($"{Named(name, index)}: {v?.ToJson() ?? "nothing"} doesn't fit a {t.Name} ({why.Message})");
        }
        throw new FormatException($"{Named(name, index)}: fields of type {t.Name} aren't authorable yet");
    }

    static string Named(string name, int index) => index < 0 ? name : $"{name}[{index}]";

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "the list type is a field's own, which the behaviour's type keeps")]
    static System.Collections.IList NewList(Type t) => (System.Collections.IList)Activator.CreateInstance(t)!;

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "saved types are the game's, rooted in the player build")]
    static object MakeSerializable(Value v, Type t, string name)
    {
        if (v.Kind != ValueKind.Object) throw new FormatException("expected an object of fields");
        var o = Activator.CreateInstance(t, nonPublic: true)!;
        foreach (var f in FieldsOf(t))
        {
            var fv = v.Get(f.Name);
            if (fv == null) foreach (var former in f.FormerNames) if ((fv = v.Get(former)) != null) break;
            if (fv != null) f.SetOn(o, fv);
        }
        return o;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "named asset types are made by the module that declares them, which keeps their constructors")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "as above")]
    static NamedAsset MakeNamed(Type t, string name)
    {
        var a = (NamedAsset)ScriptableObject.CreateInstance(t);
        a.assetName = name;
        a.name = name;
        return a;
    }

    public static Value ToValue(object o, Type t) => ToValue(o, t, 0);

    static Value ToValue(object o, Type t, int depth)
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
            case Object asset: return asset.assetPath == null ? Value.Null : Value.Of(asset.assetPath);
        }
        if (ElementOf(t) is { } element && o is System.Collections.IList items)
        {
            var values = new Value[items.Count];
            for (int i = 0; i < values.Length; i++) values[i] = ToValue(items[i], element, depth);
            return Value.Array(values);
        }
        if (IsSerializable(o.GetType()))
        {
            if (depth > 10) return Value.Null;   // as Unity, which stops nesting at ten
            var fields = FieldsOf(o.GetType());
            var members = new List<KeyValuePair<string, Value>>(fields.Length);
            foreach (var f in fields) members.Add(new(f.Name, f.GetFrom(o, depth + 1)));
            return Value.Object(members);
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
    /// <summary>Per phase (FixedUpdate, Update, LateUpdate): whether the type overrides it. A scene doesn't call the
    /// ones it doesn't: most components (Transforms, colliders) have none, and the Overworld has thousands.</summary>
    internal readonly bool[] phaseUse = new bool[3];
    /// <summary>Whether the type has its own FixedUpdate, Update or LateUpdate.</summary>
    public bool RunsEachFrame => phaseUse[0] || phaseUse[1] || phaseUse[2];
    // stats slots for its FixedUpdate, Update, LateUpdate, Awake, OnEnable and Start (Profiler.Stats), made the first
    // time they're timed; "script T.Update", apart from a zone the script names "T.Update" itself (Bards' ProfilerMarkers do)
    readonly int[] statSlots = [-2, -2, -2, -2, -2, -2];
    static readonly string[] statNames = [".FixedUpdate", ".Update", ".LateUpdate", ".Awake", ".OnEnable", ".Start"];

    internal int StatSlot(int phase)
    {
        if (statSlots[phase] == -2) statSlots[phase] = Kettle.Platform.Profiler.Slot("script " + Name + statNames[phase]);
        return statSlots[phase];
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "a base class's private fields: the game's are rooted in the player build, and Kettle's are kept by DynamicDependency where they're registered (the trim-kept-fields check)")]
    internal ComponentType(string name, [DynamicallyAccessedMembers(Members)] Type type, Func<Behaviour> make, bool engine = false)
    {
        Name = name; Type = type; this.make = make;
        Order = type.GetCustomAttribute<OrderAttribute>()?.Order ?? 0;
        Engine = engine;
        RunsStopped = engine ? !type.IsDefined(typeof(PlayOnlyAttribute), true)
            : type.IsDefined(typeof(ExecuteAlwaysAttribute), false) || type.IsDefined(typeof(ExecuteInEditModeAttribute), false);
        var fields = new List<FieldBinding>();
        foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            if (f.IsInitOnly || f.IsLiteral || f.GetCustomAttribute<LiveOnlyAttribute>() != null || SaveFlags.NotSaved(f) || !FieldBinding.Supported(f.FieldType)) continue;
            fields.Add(new FieldBinding(f));
        }
        // Unity's [SerializeField]: private and protected fields saved too, the base classes' included
        for (var t = type; t != null && t != typeof(Behaviour); t = t.BaseType)
            foreach (var f in t.GetFields(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                if (!f.IsInitOnly && !SaveFlags.NotSaved(f) && f.IsDefined(typeof(SerializeFieldAttribute), false) && FieldBinding.Supported(f.FieldType))
                    fields.Add(new FieldBinding(f));
        Fields = fields;
        phaseUse[0] = Overrides(type, "FixedUpdate"); phaseUse[1] = Overrides(type, "Update"); phaseUse[2] = Overrides(type, "LateUpdate");
        // the code's defaults, for `clear` and for fields a file doesn't mention
        Behaviour sample;
        try { sample = make(); }
        catch (Exception e)
        {
            // the game's own constructor or field initializer: this type has no defaults, the others register
            var why = e is TargetInvocationException { InnerException: { } inner } ? inner : e;
            Log.Error($"{name} can't be made: {why.GetType().Name}: {why.Message}");
            return;
        }
        foreach (var f in fields) defaults[f.Name] = f.Raw(sample);
    }

    // NonPublicMethods: the phases a type overrides are protected (Overrides reads them in a trimmed build too)
    internal const DynamicallyAccessedMemberTypes Members = DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields
        | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.NonPublicMethods;

    // Whether the type (or a base of its own) overrides Behaviour's empty phase (protected, as are its overrides); true
    // when that can't be told
    static bool Overrides([DynamicallyAccessedMembers(Members)] Type type, string phase) =>
        type.GetMethod(phase, BindingFlags.Instance | BindingFlags.NonPublic, Type.EmptyTypes) is not { } m
        || m.DeclaringType != typeof(Behaviour);

    /// <summary>An engine component (registered by a module), not a game script.</summary>
    public readonly bool Engine;
    /// <summary>Whether it runs while the editor is stopped: an engine component unless [PlayOnly], a game script only
    /// with [ExecuteAlways] or [ExecuteInEditMode]. The others sleep (no Awake, no OnEnable) until Play.</summary>
    public readonly bool RunsStopped;

    public Behaviour Create() => make();

    /// <summary>The same type registered again, its fields read afresh (a hot reload patch added one).</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2077", Justification = "editor only: hot reload; the type was registered with these members")]
    internal ComponentType Again() => new(Name, Type, make, Engine);
    public FieldBinding Field(string name)
    {
        // indexed, not foreach: Fields is an IReadOnlyList, whose enumerator would be boxed (40 B a call)
        var fields = Fields;
        for (int i = 0; i < fields.Count; i++) if (fields[i].Name == name) return fields[i];
        for (int i = 0; i < fields.Count; i++) if (Array.IndexOf(fields[i].FormerNames, name) >= 0) return fields[i];   // [FormerlySerializedAs]
        return null;
    }
    public object Default(string field) => field != null && defaults.TryGetValue(field, out var d) ? d : null;
}

/// <summary>The component types a runtime knows, by saved type name. Types it doesn't know are kept as
/// <see cref="DataComponent"/>s, so their saved fields still read and write.</summary>
public sealed partial class ComponentTypes
{
    readonly Dictionary<string, ComponentType> byName = new();
    readonly Dictionary<Type, ComponentType> byType = new();

    public ComponentTypes() { Register<Transform>(); }

    // the assemblies engine components came from (a module's): a later Register(assembly) of one keeps them engine's
    readonly HashSet<Assembly> engineAssemblies = new() { typeof(Behaviour).Assembly };

    /// <summary>An engine component (a module's own types).</summary>
    public ComponentType Register<[DynamicallyAccessedMembers(ComponentType.Members)] T>() where T : Behaviour, new()
    {
        engineAssemblies.Add(typeof(T).Assembly);
        return Add(new ComponentType(typeof(T).Name, typeof(T), static () => new T(), engine: true));
    }

    /// <summary>Registers every concrete behaviour type of an assembly (the editor; the player roots its own assembly
    /// so its types keep their fields ahead of time).</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "game assemblies are rooted in the player build")]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "game assemblies are rooted in the player build")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "game assemblies are rooted in the player build")]
    public int Register(Assembly assembly) => Register(assembly, onlyNew: false);

    /// <summary>Registers the behaviour types of <paramref name="assembly"/> not known yet: those a hot reload patch
    /// added to the running scripts (the known ones keep their registrations).</summary>
    public int RegisterNew(Assembly assembly) => Register(assembly, onlyNew: true);

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "game assemblies are rooted in the player build")]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "game assemblies are rooted in the player build")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "game assemblies are rooted in the player build")]
    int Register(Assembly assembly, bool onlyNew)
    {
        RegisterAssets(assembly);
        int n = 0;
        foreach (var t in assembly.GetTypes())
        {
            if (onlyNew && byType.ContainsKey(t)) continue;
            if (!typeof(Behaviour).IsAssignableFrom(t) || t.IsAbstract || t == typeof(DataComponent) || t.GetConstructor(Type.EmptyTypes) == null) continue;
            var type = t;
            Add(new ComponentType(t.Name, type, () => (Behaviour)Activator.CreateInstance(type), engine: engineAssemblies.Contains(assembly)));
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
        foreach (var (name, t) in assetTypes.ToList()) if (t.Assembly == assembly) assetTypes.Remove(name);
        FieldBinding.Forget(assembly);
    }

    ComponentType Add(ComponentType c)
    {
        byName[c.Name] = c;   // a newer registration (hot reload) replaces the older one
        byType[c.Type] = c;
        return c;
    }

    /// <summary>Reads the fields of every registered type that is <paramref name="type"/> or derives from it again (a hot
    /// reload patch added a field to it). Returns the types read again.</summary>
    public List<ComponentType> Refresh(Type type)
    {
        var again = new List<ComponentType>();
        foreach (var c in byType.Values.Where(c => type.IsAssignableFrom(c.Type)).ToList()) again.Add(Add(c.Again()));
        ScriptHandlers.ClearCaches();
        FieldBinding.Forget(type.Assembly);   // the saved-field lists of its plain classes and assets, read again when asked
        return again;
    }

    public ComponentType Get(string name) => name != null && byName.TryGetValue(name, out var c) ? c : null;
    public ComponentType Of(Type t) => t != null && byType.TryGetValue(t, out var c) ? c : null;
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
