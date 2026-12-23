using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace Kettle.Checks;

/// <summary>What still holds unloaded scripts: walks everything reachable from the static fields of every assembly that
/// stays, and says the way to each object, type or handler that belongs to a collectible one. <c>KETTLE_LEAK_WHO=1</c>
/// runs it when the leak report says "unloaded but still held". (Threads' stacks, GC handles and the statics of
/// generic types nothing reachable is made of aren't seen: nothing found points there.)</summary>
static class WhoHolds
{
    sealed record Way(Way From, string Step);

    public static string Report(int most = 12)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var next = new Queue<(object o, Way way)>();
        var fields = new Dictionary<Type, FieldInfo[]>();
        var found = new List<string>();
        var named = new HashSet<string>();   // one line for each static field that holds something
        void Found(Way way, string what)
        {
            var top = way;
            while (top.From != null) top = top.From;
            if (named.Add(top.Step)) found.Add(Say(way, what));
        }
        void Add(object o, Way from, string step)
        {
            if (o == null || o is string || o is Pointer || !seen.Add(o)) return;
            next.Enqueue((o, new Way(from, step)));
        }
        void Statics(Type t)
        {
            foreach (var f in t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (f.IsLiteral || !Holds(f.FieldType)) continue;
                try { Add(f.GetValue(null), null, (t.FullName ?? t.Name) + "." + f.Name); } catch (Exception) { }   // a static constructor that needs more than this
            }
        }
        var generics = new HashSet<Type>();   // a generic type's statics are each closed type's own: those met on the way
        var statics = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsCollectible && !a.IsDynamic).OrderBy(a => a.GetName().Name!.StartsWith("Kettle", StringComparison.Ordinal) ? 0 : 1);
        foreach (var a in statics)
        {
            Type[] types;
            try { types = a.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
            foreach (var t in types)
            {
                if (!t.ContainsGenericParameters && t != typeof(WhoHolds)) Statics(t);
            }
        }
        while (next.Count > 0 && found.Count < most)
        {
            var (o, way) = next.Dequeue();
            if (o is WeakReference) continue;
            if (o is MemberInfo m) { if (m.IsCollectible && m is not (System.Reflection.Emit.DynamicMethod or System.Reflection.Emit.TypeBuilder)) Found(way, Name(m)); continue; }
            if (o is Assembly asm) { if (asm.IsCollectible && !asm.IsDynamic) Found(way, asm.GetName().Name); continue; }
            var type = o.GetType();
            if (type.IsCollectible) { Found(way, Name(type)); continue; }
            if (type.IsArray)
            {
                if (!Holds(type.GetElementType()!)) continue;
                int i = 0;
                foreach (var x in (Array)o) Add(x, way, $"[{i++}]");
                continue;
            }
            for (var t = type; t != null; t = t.BaseType)
            {
                if (t.IsGenericType && generics.Add(t)) Statics(t);
                if (!fields.TryGetValue(t, out var fs))
                    fields[t] = fs = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(f => Holds(f.FieldType)).ToArray();
                foreach (var f in fs) try { Add(f.GetValue(o), way, "." + f.Name); } catch (Exception) { }
            }
        }
        return found.Count == 0 ? $"nothing among {seen.Count} objects reachable from statics holds them" : string.Join("\n", found);
    }

    static string Name(MemberInfo m)
    {
        try { return $"{m.GetType().Name} {m.DeclaringType?.Name}.{m.Name}"; } catch (Exception) { return m.GetType().Name; }   // types still being emitted have no whole name
    }

    static bool Holds(Type t) => !t.IsPrimitive && !t.IsPointer && !t.IsByRef && !t.IsByRefLike && !t.IsFunctionPointer && !t.IsEnum && t != typeof(string)
        && (!t.IsValueType || RuntimeHelpersHas(t));
    static bool RuntimeHelpersHas(Type t) => (bool)typeof(RuntimeHelpers).GetMethod(nameof(RuntimeHelpers.IsReferenceOrContainsReferences))!.MakeGenericMethod(t).Invoke(null, null)!;

    static string Say(Way way, string what)
    {
        var steps = new List<string>();
        for (var w = way; w != null; w = w.From) steps.Add(w.Step);
        steps.Reverse();
        return "  held by " + new StringBuilder().AppendJoin("", steps) + " -> " + what;
    }
}
