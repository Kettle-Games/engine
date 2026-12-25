using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Kettle;

/// <summary>
/// The state rule of a hot swap that rebuilds (not a patch in place): the old code's objects become the new code's,
/// with every field carried by name. The game's own types are rebuilt deeply (classes, structs, arrays, lists,
/// dictionaries, sets, queues), shared references stay shared and cycles intact (each old object maps to one new one).
/// Delegates are rebound to the same-named method of the new code, or dropped. A field that no longer fits (its type
/// changed, or it is gone) keeps its value as data on the new object, and a later swap that has the field again gets it
/// back. Engine objects that hold the game's objects (a UnityEvent's listeners, a list of behaviours) are fixed in
/// place. Editor only: reflection throughout.
/// </summary>
[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "editor only: game assemblies loaded from the compiler")]
[UnconditionalSuppressMessage("Trimming", "IL2055", Justification = "editor only")]
[UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "editor only")]
[UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "editor only")]
[UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "editor only")]
[UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "editor only")]
[UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "editor only")]
[UnconditionalSuppressMessage("Trimming", "IL2077", Justification = "editor only")]
[UnconditionalSuppressMessage("Trimming", "IL2080", Justification = "editor only")]
[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "editor only")]
sealed class Carrier
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    const BindingFlags Statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    readonly Assembly old, to;
    readonly Dictionary<object, object> map;
    readonly SwapReport report;
    readonly ConditionalWeakTable<object, Dictionary<string, object>> parked;
    readonly HashSet<object> visited = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<Type, Type> types = new();
    readonly Dictionary<Type, bool> mentions = new();
    readonly Dictionary<Type, FieldInfo[]> holding = new();
    readonly Dictionary<Type, bool> couldHold = new();

    public Carrier(Assembly old, Assembly to, Dictionary<object, object> map, SwapReport report, ConditionalWeakTable<object, Dictionary<string, object>> parked)
    {
        this.old = old; this.to = to; this.map = map; this.report = report; this.parked = parked;
    }

    // ---- types ----

    /// <summary>Whether <paramref name="t"/> is, or is made from, one of the old code's types.</summary>
    public bool Mentions(Type t)
    {
        if (old == null || t == null) return false;
        if (mentions.TryGetValue(t, out bool m)) return m;
        mentions[t] = false;   // a type that names itself
        m = t.Assembly == old
            || (t.HasElementType && Mentions(t.GetElementType()))
            || (t.IsGenericType && !t.IsGenericTypeDefinition && t.GetGenericArguments().Any(Mentions));
        return mentions[t] = m;
    }

    /// <summary>The new code's type for an old one (null: it's gone); other types as they are.</summary>
    public Type MapType(Type t)
    {
        if (!Mentions(t)) return t;
        if (types.TryGetValue(t, out var known)) return known;
        Type n = null;
        try
        {
            if (t.IsArray)
            {
                var e = MapType(t.GetElementType());
                n = e == null ? null : t.IsSZArray ? e.MakeArrayType() : e.MakeArrayType(t.GetArrayRank());
            }
            else if (t.IsGenericType && !t.IsGenericTypeDefinition)
            {
                var def = t.GetGenericTypeDefinition();
                var nd = def.Assembly == old ? to.GetType(def.FullName!) : def;
                var args = t.GetGenericArguments().Select(MapType).ToArray();
                n = nd == null || args.Any(a => a == null) ? null : nd.MakeGenericType(args);
            }
            else if (t.Assembly == old) n = to.GetType(t.FullName!);
        }
        catch (ArgumentException) { n = null; }   // a generic constraint the new type no longer meets
        return types[t] = n;
    }

    bool NeedsWork(object v) => v != null && (map.ContainsKey(v) || Mentions(v.GetType()) || v is Delegate d && DelegateMentions(d));

    bool DelegateMentions(Delegate d)
    {
        foreach (var h in d.GetInvocationList())
            if (Mentions(h.Method.DeclaringType) || (h.Target != null && (map.ContainsKey(h.Target) || Mentions(h.Target.GetType())))) return true;
        return false;
    }

    // ---- values ----

    /// <summary><paramref name="v"/> as a value of <paramref name="newType"/> (the new code's), when that makes sense.</summary>
    public bool Convert(object v, Type newType, out object result)
    {
        result = null;
        if (v == null) return !newType.IsValueType || Nullable.GetUnderlyingType(newType) != null;
        if (map.TryGetValue(v, out var known)) { result = known; return newType.IsInstanceOfType(known); }
        var vt = v.GetType();
        if (!Mentions(vt))
        {
            if (v is Delegate d) { result = DelegateMentions(d) ? Rebind(d, vt) : d; return result != null && newType.IsInstanceOfType(result); }
            FixInPlace(v, 0);
            if (newType.IsInstanceOfType(v)) { result = v; return true; }
            return Coerce(v, newType, out result);
        }
        var nt = MapType(vt);
        if (nt == null) return false;
        if (nt.IsEnum)
        {
            string name = Enum.GetName(vt, v);
            result = name != null && Enum.IsDefined(nt, name) ? Enum.Parse(nt, name) : Enum.ToObject(nt, System.Convert.ToInt64(v, CultureInfo.InvariantCulture));
            if (newType.IsInstanceOfType(result)) return true;
            return Coerce(result, newType, out result);
        }
        if (!newType.IsAssignableFrom(nt)) return Coerce(v, newType, out result);   // e.g. a list that became an array
        if (typeof(Delegate).IsAssignableFrom(nt)) { result = Rebind((Delegate)v, nt); return result != null; }
        if (v is Task task && nt.IsGenericType && nt.GetGenericTypeDefinition() == typeof(Task<>))
        {
            result = typeof(Carrier).GetMethod(nameof(Follow), BindingFlags.NonPublic | BindingFlags.Instance)!
                .MakeGenericMethod(nt.GetGenericArguments()[0]).Invoke(this, [task]);
            map[v] = result;
            return true;
        }
        if (v is System.Array a) return Array(a, nt, out result);
        if (nt.Assembly != to && !nt.IsValueType) return Collection(v, nt, out result);
        return Object(v, nt, out result);
    }

    /// <summary>A task of the old code's result type (work started before the reload) as one of the new code's: its
    /// result is carried when it has one, now or when it finishes.</summary>
    Task<T> Follow<T>(Task old)
    {
        if (old.IsCompletedSuccessfully) return Task.FromResult(Result<T>(old));
        if (old.IsFaulted) return Task.FromException<T>(old.Exception!.InnerException ?? old.Exception);
        if (old.IsCanceled) return Task.FromCanceled<T>(new CancellationToken(true));
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        old.ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully)
            {
                T r;
                lock (map) r = Result<T>(t);   // after the swap: it holds the map while it runs
                done.TrySetResult(r);
            }
            else if (t.IsFaulted) done.TrySetException(t.Exception!.InnerExceptions);
            else done.TrySetCanceled();
        }, TaskScheduler.Default);
        report.Details.Add($"a Task<{Name(typeof(T))}> still running: its result follows when it finishes");
        return done.Task;
    }

    T Result<T>(Task t)
    {
        var v = t.GetType().GetProperty("Result")!.GetValue(t);
        if (Convert(v, typeof(T), out var r)) return (T)r;
        Drop($"the result of a Task<{Name(typeof(T))}>", null);
        return default;
    }

    bool Array(System.Array a, Type nt, out object result)
    {
        var et = nt.GetElementType()!;
        int rank = a.Rank;
        var lengths = new int[rank];
        for (int r = 0; r < rank; r++) lengths[r] = a.GetLength(r);
        var n = System.Array.CreateInstance(et, lengths);
        map[a] = n;
        result = n;
        var index = new int[rank];
        for (int i = 0; i < a.Length; i++)
        {
            for (int r = rank - 1, k = i; r >= 0; r--) { index[r] = k % lengths[r]; k /= lengths[r]; }
            var e = a.GetValue(index);
            if (Convert(e, et, out var ne)) n.SetValue(ne, index);
            else Drop($"an element of {Name(a.GetType())}", e);
        }
        return true;
    }

    /// <summary>A collection of the framework's (List, Dictionary, HashSet, Queue, Stack...) of the game's types.</summary>
    bool Collection(object v, Type nt, out object result)
    {
        result = null;
        if (nt.GetConstructor(Type.EmptyTypes) == null) return false;
        if (v is IDictionary dict && typeof(IDictionary).IsAssignableFrom(nt))
        {
            var (kt, vt) = Pair(nt);
            var n = (IDictionary)Activator.CreateInstance(nt)!;
            map[v] = n; result = n;
            foreach (DictionaryEntry e in dict)
            {
                if (Convert(e.Key, kt, out var k) && k != null && Convert(e.Value, vt, out var val)) n[k] = val;
                else Drop($"an entry of {Name(v.GetType())}", e.Key);
            }
            return true;
        }
        var et = Element(nt);
        if (et == null || v is not IEnumerable items) return false;
        if (typeof(IList).IsAssignableFrom(nt))
        {
            var n = (IList)Activator.CreateInstance(nt)!;
            map[v] = n; result = n;
            foreach (var e in items)
                if (Convert(e, et, out var ne)) n.Add(ne); else Drop($"an item of {Name(v.GetType())}", e);
            return true;
        }
        var add = nt.GetMethod("Add", [et]) ?? nt.GetMethod("Enqueue", [et]) ?? nt.GetMethod("Push", [et]);
        if (add == null) return false;
        var made = Activator.CreateInstance(nt)!;
        map[v] = made; result = made;
        var list = items.Cast<object>().ToList();
        if (add.Name == "Push") list.Reverse();   // a stack enumerates top first
        var arg = new object[1];
        foreach (var e in list)
        {
            if (Convert(e, et, out arg[0])) add.Invoke(made, arg); else Drop($"an item of {Name(v.GetType())}", e);
        }
        return true;
    }

    /// <summary>One of the game's objects (or structs) as the new code's: made, then each field carried.</summary>
    bool Object(object v, Type nt, out object result)
    {
        result = null;
        if (nt.IsAbstract || nt.IsInterface) return false;
        object n;
        if (nt.IsValueType || typeof(Object).IsAssignableFrom(nt)) n = RuntimeHelpers.GetUninitializedObject(nt);
        else
        {
            // a plain class: its constructor runs, so a new field starts at its initializer, as on a new behaviour
            try { n = nt.GetConstructor(Instance & ~BindingFlags.DeclaredOnly, Type.EmptyTypes) is { } c ? c.Invoke(null) : RuntimeHelpers.GetUninitializedObject(nt); }
            catch (TargetInvocationException) { n = RuntimeHelpers.GetUninitializedObject(nt); }
        }
        if (!nt.IsValueType) map[v] = n;   // before its fields: a cycle finds it
        CopyFields(v, n, gameOnly: false);
        result = n;
        return true;
    }

    /// <summary>Carries each field of <paramref name="from"/> to <paramref name="into"/> by name. With
    /// <paramref name="gameOnly"/> (a behaviour: the engine sets its own fields), only the game's classes' fields.</summary>
    public void CopyFields(object from, object into, bool gameOnly)
    {
        if (into is DataComponent) return;   // a behaviour whose type is gone keeps its values as data already
        var plan = PlanFor(from.GetType(), into.GetType(), gameOnly);
        foreach (var (f, nf) in plan.Fields)
        {
            var v = f.GetValue(from);
            if (nf == null) { Park(into, f, v, "gone"); continue; }
            if (Convert(v, nf.FieldType, out var nv)) { nf.SetValue(into, nv); report.FieldsCopied++; }
            else Park(into, f, v, $"{Name(f.FieldType)} → {Name(nf.FieldType)}");
        }
        // values kept as data by an earlier swap: back if the new code has their field again
        if (parked.TryGetValue(from, out var waiting))
        {
            var nType = into.GetType();
            foreach (var (name, v) in waiting)
            {
                if (plan.Had.Contains(name)) continue;   // the old object had the field after all
                var nf = FindField(nType, name, gameOnly);
                if (nf != null && Convert(v, nf.FieldType, out var nv)) { nf.SetValue(into, nv); report.Restored++; report.Details.Add($"{Name(nType)}.{name} restored"); }
                else Keep(into, name, v);
            }
        }
    }

    sealed record Plan((FieldInfo Old, FieldInfo New)[] Fields, HashSet<string> Had);
    readonly Dictionary<(Type, Type, bool), Plan> plans = new();

    /// <summary>Which old field goes to which new one (null: it's gone), once per pair of types.</summary>
    Plan PlanFor(Type oldType, Type newType, bool gameOnly)
    {
        if (plans.TryGetValue((oldType, newType, gameOnly), out var known)) return known;
        var fields = new List<(FieldInfo, FieldInfo)>();
        var had = new HashSet<string>(StringComparer.Ordinal);
        for (var t = oldType; t != null && t != typeof(object); t = t.BaseType)
        {
            bool game = Mentions(t);
            if (!game && gameOnly) break;
            var nt = game ? Level(newType, MapType(t)) : t;
            foreach (var f in t.GetFields(Instance))
            {
                had.Add(f.Name);
                fields.Add((f, nt == t ? f : nt?.GetField(f.Name, Instance)));
            }
        }
        return plans[(oldType, newType, gameOnly)] = new Plan(fields.ToArray(), had);
    }

    Type Level(Type chain, Type wanted)
    {
        if (wanted == null) return null;
        for (var t = chain; t != null; t = t.BaseType) if (t == wanted) return t;
        return null;
    }

    FieldInfo FindField(Type t, string name, bool gameOnly)
    {
        for (; t != null && t != typeof(object); t = t.BaseType)
        {
            if (gameOnly && t.Assembly != to) break;
            if (t.GetField(name, Instance) is { } f) return f;
        }
        return null;
    }

    /// <summary>A field the new object has no place for: its value is kept as data (when it holds nothing of the old
    /// code's), for a later swap whose code has the field again.</summary>
    void Park(object into, FieldInfo f, object v, string why)
    {
        string where = $"{Name(f.DeclaringType)}.{f.Name}";
        if (v == null || (v.GetType().IsValueType && v.Equals(RuntimeHelpers.GetUninitializedObject(v.GetType())))) { report.Details.Add($"{where} ({why}) was empty"); return; }
        if (NeedsWork(v)) { Drop($"{where} ({why})", null); return; }
        FixInPlace(v, 0);
        Keep(into, f.Name, v);
        report.Parked++;
        report.Details.Add($"{where} ({why}) kept as data");
    }

    void Keep(object into, string name, object v)
    {
        var dict = parked.GetOrCreateValue(into);
        dict[name] = v;
    }

    void Drop(string what, object value)
    {
        report.Drop(what);
        if (value != null) report.Details.Add($"dropped {what}: {value}");
    }

    /// <summary>A value whose type changed: a number to another number, a collection to another kind of collection.</summary>
    bool Coerce(object v, Type newType, out object result)
    {
        result = null;
        var target = Nullable.GetUnderlyingType(newType) ?? newType;
        if (v is IConvertible && (target.IsPrimitive || target == typeof(decimal) || target == typeof(string)) && !v.GetType().IsEnum)
        {
            try { result = System.Convert.ChangeType(v, target, CultureInfo.InvariantCulture); return true; }
            catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException) { return false; }
        }
        if (target.IsEnum && v is IConvertible && v.GetType().IsPrimitive)
        {
            result = Enum.ToObject(target, System.Convert.ToInt64(v, CultureInfo.InvariantCulture)); return true;
        }
        if (v is IEnumerable && v is not string && (target.IsSZArray || (typeof(IList).IsAssignableFrom(target) && target.GetConstructor(Type.EmptyTypes) != null)))
        {
            var et = target.IsArray ? target.GetElementType()! : Element(target);
            if (et == null) return false;
            var list = new List<object>();
            foreach (var e in (IEnumerable)v)
            {
                if (!Convert(e, et, out var ne)) return false;
                list.Add(ne);
            }
            if (target.IsArray)
            {
                var arr = System.Array.CreateInstance(et, list.Count);
                for (int i = 0; i < list.Count; i++) arr.SetValue(list[i], i);
                result = arr;
            }
            else
            {
                var l = (IList)Activator.CreateInstance(target)!;
                foreach (var e in list) l.Add(e);
                result = l;
            }
            return true;
        }
        return false;
    }

    static Type Element(Type t)
    {
        foreach (var i in t.GetInterfaces())
            if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>)) return i.GetGenericArguments()[0];
        return null;
    }

    static (Type, Type) Pair(Type t)
    {
        foreach (var i in t.GetInterfaces())
            if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>)) { var a = i.GetGenericArguments(); return (a[0], a[1]); }
        return (typeof(object), typeof(object));
    }

    // ---- delegates ----

    /// <summary>Each handler of <paramref name="d"/> on the new code: its target carried, its method found by name and
    /// parameters. A handler whose method is gone is dropped (noted). Null when none is left.</summary>
    public Delegate Rebind(Delegate d, Type type)
    {
        Delegate result = null;
        foreach (var h in d.GetInvocationList())
        {
            var m = h.Method;
            object target = h.Target;
            if (target != null && !Convert(target, typeof(object), out target)) { Drop($"a handler {Name(m.DeclaringType)}.{m.Name} (its object)", null); continue; }
            var nm = Mentions(m.DeclaringType) ? Method(m, target?.GetType() ?? MapType(m.DeclaringType)) : m;
            Delegate nd = null;
            if (nm != null)
                nd = nm.IsStatic && target == null ? Delegate.CreateDelegate(type, nm, false) : Delegate.CreateDelegate(type, target, nm, false);
            if (nd == null) { Drop($"a handler {Name(m.DeclaringType)}.{m.Name}", null); continue; }
            result = Delegate.Combine(result, nd);
        }
        if (result != null) report.Rebound++;
        return result;
    }

    MethodInfo Method(MethodInfo m, Type on)
    {
        if (on == null || m.IsGenericMethod) return null;
        var ps = m.GetParameters().Select(p => MapType(p.ParameterType)).ToArray();
        if (ps.Any(p => p == null)) return null;
        var ret = MapType(m.ReturnType);
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        for (var t = on; t != null; t = t.BaseType)
            foreach (var c in t.GetMethods(all | BindingFlags.DeclaredOnly))
                if (c.Name == m.Name && c.IsStatic == m.IsStatic && !c.IsGenericMethodDefinition && c.ReturnType == ret
                    && c.GetParameters().Select(p => p.ParameterType).SequenceEqual(ps))
                    return c;
        return null;
    }

    // ---- objects of the engine's that hold the game's ----

    /// <summary>Fixes, in place, a framework collection or an engine object that may hold the old code's objects or
    /// handlers: each such value becomes the new code's. Values it can't carry become null (noted).</summary>
    public void FixInPlace(object v, int depth)
    {
        if (v == null || v is string || v.GetType().IsValueType || Mentions(v.GetType()) || !visited.Add(v)) return;
        switch (v)
        {
            case System.Array a when a.Rank == 1 && CouldHold(a.GetType().GetElementType()):
                var et = a.GetType().GetElementType();
                for (int i = 0; i < a.Length; i++) Fix(a.GetValue(i), et, x => a.SetValue(x, i), depth);
                return;
            case System.Array:
                return;
            case IList list when !list.IsReadOnly && !list.IsFixedSize && CouldHold(Element(v.GetType()) ?? typeof(object)):
                var lt = Element(v.GetType()) ?? typeof(object);
                for (int i = 0; i < list.Count; i++) Fix(list[i], lt, x => list[i] = x, depth);
                return;
            case IDictionary dict when !dict.IsReadOnly:
                var (kt, vt) = Pair(v.GetType());
                if (!CouldHold(kt) && !CouldHold(vt)) return;
                var entries = new List<DictionaryEntry>();
                bool changed = false;
                foreach (DictionaryEntry e in dict)
                {
                    object k = e.Key, val = e.Value;
                    if (NeedsWork(k)) { changed = true; if (!Convert(k, kt, out k) || k == null) { Drop($"an entry of {Name(v.GetType())}", null); continue; } }
                    if (NeedsWork(val)) { changed = true; if (!Convert(val, vt, out val)) { Drop($"an entry of {Name(v.GetType())}", null); val = null; } }
                    else FixInPlace(val, depth + 1);
                    entries.Add(new DictionaryEntry(k, val));
                }
                if (!changed) return;
                dict.Clear();
                foreach (var e in entries) dict[e.Key] = e.Value;
                return;
        }
        if (depth > 3 || v is Object || v is Entity || v is LiveScene || v is Runtime) return;
        var asm = v.GetType().Assembly.GetName().Name ?? "";
        if (!asm.StartsWith("Kettle", StringComparison.Ordinal)) return;   // the framework's own objects: not walked
        FixFields(v, depth + 1);
    }

    /// <summary>Each field of an engine object (a behaviour of the engine's, a UnityEvent) that could hold the game's.</summary>
    public void FixFields(object o, int depth)
    {
        foreach (var f in HoldingFields(o.GetType()))
        {
            var v = f.GetValue(o);
            if (v == null) continue;
            Fix(v, f.FieldType, x => f.SetValue(o, x), depth);
        }
    }

    void Fix(object v, Type slot, Action<object> set, int depth)
    {
        if (v == null) return;
        if (NeedsWork(v))
        {
            if (Convert(v, slot, out var nv)) set(nv);
            else { Drop($"a {Name(v.GetType())} held by the engine", null); if (!slot.IsValueType) set(null); }
        }
        else FixInPlace(v, depth);
    }

    FieldInfo[] HoldingFields(Type type)
    {
        if (holding.TryGetValue(type, out var known)) return known;
        var list = new List<FieldInfo>();
        for (var t = type; t != null && t != typeof(object); t = t.BaseType)
            foreach (var f in t.GetFields(Instance))
                if (!f.IsLiteral && CouldHold(f.FieldType)) list.Add(f);
        return holding[type] = list.ToArray();
    }

    /// <summary>Whether a field of this type could hold one of the game's objects or handlers.</summary>
    bool CouldHold(Type t)
    {
        if (t == null) return true;
        if (couldHold.TryGetValue(t, out bool c)) return c;
        couldHold[t] = false;   // a type that holds itself
        bool engine = t.Assembly.GetName().Name?.StartsWith("Kettle", StringComparison.Ordinal) == true;
        if (t.IsPrimitive || t.IsEnum || t.IsPointer || t == typeof(string) || t == typeof(Type) || t.IsSubclassOf(typeof(MemberInfo))) c = false;
        else if (typeof(Delegate).IsAssignableFrom(t)) c = true;
        else if (t.HasElementType) c = CouldHold(t.GetElementType());
        else if (t.IsGenericType && t.GetGenericArguments().Any(CouldHold)) c = true;
        else if (t.IsValueType) c = false;
        else if (t == typeof(object) || t.IsInterface) c = true;
        else if (!t.IsSealed && (engine || t.IsAbstract)) c = true;   // a game type may derive from it
        else if (engine && !typeof(Object).IsAssignableFrom(t) && t != typeof(Entity)) c = HoldingFields(t).Length > 0;
        else c = false;
        return couldHold[t] = c;
    }

    // ---- statics ----

    /// <summary>Every static of the old code's types onto the new code's same-named static. A readonly static keeps the
    /// new code's value, refilled when it is a collection (a registry).</summary>
    public void CarryStatics()
    {
        Type[] all;
        try { all = old.GetTypes(); } catch (ReflectionTypeLoadException e) { all = e.Types.Where(t => t != null).ToArray()!; }
        foreach (var t in all)
        {
            if (t.IsGenericTypeDefinition || t.Name.Contains('<') || t.IsEnum || typeof(Delegate).IsAssignableFrom(t)) continue;
            FieldInfo[] fields;
            try { fields = t.GetFields(Statics); } catch (TypeLoadException) { continue; }
            if (fields.All(f => f.IsLiteral)) continue;
            var nt = MapType(t);
            foreach (var f in fields)
            {
                if (f.IsLiteral || f.Name.StartsWith("<>", StringComparison.Ordinal)) continue;
                object v;
                try { v = f.GetValue(null); } catch (Exception e) when (e is TypeInitializationException or TargetInvocationException) { break; }   // its static initializer throws: that class has none
                string where = $"static {Name(t)}.{f.Name}";
                var nf = nt?.GetField(f.Name, Statics);
                if (nf == null || nf.IsLiteral)
                {
                    if (v != null && !(v.GetType().IsValueType && v.Equals(RuntimeHelpers.GetUninitializedObject(v.GetType())))) Drop($"{where} (gone)", v);
                    continue;
                }
                object nv;
                bool fits;
                try { fits = Convert(v, nf.FieldType, out nv); }   // the game's own code may run (a key's GetHashCode)
                catch (Exception e) { Drop($"{where} ({e.GetType().Name})", null); continue; }
                if (!fits) { Drop($"{where} ({Name(f.FieldType)} → {Name(nf.FieldType)})", v); continue; }
                try
                {
                    if (!nf.IsInitOnly) { nf.SetValue(null, nv); report.StaticsCarried++; }
                    else if (Refill(nf.GetValue(null), nv)) report.StaticsCarried++;
                }
                catch (Exception e) when (e is FieldAccessException or TargetInvocationException or TypeInitializationException)
                {
                    Drop($"{where} ({e.GetType().Name})", null);
                }
            }
        }
    }

    static bool Refill(object into, object from)
    {
        if (into == null || from == null || ReferenceEquals(into, from)) return false;
        if (into is IDictionary d && from is IDictionary s && !d.IsReadOnly)
        {
            d.Clear();
            foreach (DictionaryEntry e in s) d[e.Key] = e.Value;
            return true;
        }
        if (into is IList l && from is IList sl && !l.IsReadOnly && !l.IsFixedSize)
        {
            l.Clear();
            foreach (var e in sl) l.Add(e);
            return true;
        }
        var add = into.GetType().GetMethod("Add", [Element(into.GetType()) ?? typeof(object)]);
        var clear = into.GetType().GetMethod("Clear", Type.EmptyTypes);
        if (add == null || clear == null || from is not IEnumerable items) return false;
        clear.Invoke(into, null);
        foreach (var e in items) add.Invoke(into, [e]);
        return true;
    }

    static string Name(Type t)
    {
        if (t == null) return "?";
        if (!t.IsGenericType) return t.Name;
        string n = t.Name;
        int tick = n.IndexOf('`');
        return (tick > 0 ? n[..tick] : n) + "<" + string.Join(", ", t.GetGenericArguments().Select(Name)) + ">";
    }
}
