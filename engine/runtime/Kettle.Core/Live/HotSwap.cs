using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Kettle;

/// <summary>What a hot swap did.</summary>
public sealed class SwapReport
{
    public int Swapped, Removed, FieldsCopied;
    public readonly List<string> Notes = new();
    public override string ToString() => $"{Swapped} behaviour{(Swapped == 1 ? "" : "s")} swapped, {FieldsCopied} fields carried over" +
        (Removed > 0 ? $", {Removed} removed (their type is gone)" : "") + (Notes.Count > 0 ? "; " + string.Join("; ", Notes) : "");
}

public sealed partial class Runtime
{
    /// <summary>Hot reload (the editor only): every live behaviour and the Game whose type comes from
    /// <paramref name="from"/> is replaced by an instance of the same-named type in <paramref name="to"/>, carrying its
    /// fields over (public and private, by name, when the type still fits). Awake and Start don't run again;
    /// <c>OnReloaded</c> does. A behaviour whose type is gone is destroyed. Afterwards nothing here refers to
    /// <paramref name="from"/>, so its load context can be collected.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "editor only: game assemblies loaded from the compiler")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "editor only")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "editor only")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "editor only")]
    public SwapReport HotSwap(Assembly from, Assembly to)
    {
        var report = new SwapReport();
        Types.Forget(from);
        Types.Register(to);

        // 1. a new instance for every old one (fields are copied once all exist, so references can be remapped)
        var map = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
        var gone = new List<Behaviour>();
        foreach (var s in Scenes)
            foreach (var e in s.Entities)
                foreach (var b in e.components)
                {
                    if (b.GetType().Assembly != from) continue;
                    var ct = Types.Get(b.type?.Name ?? b.GetType().Name);
                    if (ct == null || ct.Type.Assembly != to) { gone.Add(b); continue; }
                    map[b] = ct.Create();
                }
        if (Game != null && Game.GetType().Assembly == from)
        {
            var t = to.GetType(Game.GetType().FullName!);
            if (t != null && typeof(Game).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null) map[Game] = Activator.CreateInstance(t);
            else report.Notes.Add($"game class {Game.GetType().Name} is gone; the game runs without it");
        }

        // 2. fields across
        foreach (var (o, n) in map) report.FieldsCopied += CopyFields(o, n, map, from, report);

        // 3. the new instances take the old ones' places
        foreach (var s in Scenes) s.Swap(map);
        foreach (var (o, n) in map)
        {
            if (o is not Behaviour ob) continue;
            var nb = (Behaviour)n;
            nb.entity = ob.entity; nb.componentId = ob.componentId; nb.componentName = ob.componentName;
            nb.type = Types.Of(nb.GetType());
            nb.order = nb.type?.Order ?? 0; nb.seq = ob.seq;
            nb.started = ob.started; nb.awake = ob.awake; nb.destroyed = ob.destroyed; nb.enabledInHierarchy = ob.enabledInHierarchy;
            nb.faulted = false;   // new code gets another chance
            nb.SetEnabledQuietly(ob.enabled);
            report.Swapped++;
        }
        foreach (var s in Scenes) s.Resort();
        foreach (var b in gone) { b.scene.Destroy(b); report.Removed++; }
        foreach (var s in Scenes) s.EndFrame();
        if (Game != null && map.TryGetValue(Game, out var g)) { Game = (Game)g; Game.runtime = this; }
        else if (Game != null && Game.GetType().Assembly == from) Game = null;

        WatchStatics(to);
        Problems.RemoveAll(p => p.Contains(" threw in "));

        // 4. OnReloaded, new code first time through
        foreach (var n in map.Values)
        {
            try
            {
                if (n is Behaviour b && !b.destroyed) b.OnReloaded();
                else if (n is Game game) game.OnReloaded();
            }
            catch (Exception e) { Warn($"{n.GetType().Name}.OnReloaded threw {e.GetType().Name}: {e.Message}"); }
        }
        return report;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "editor only")]
    static int CopyFields(object from, object to, Dictionary<object, object> map, Assembly old, SwapReport report)
    {
        int n = 0;
        for (var t = from.GetType(); t != null && t.Assembly == old; t = t.BaseType)
        {
            var nt = FindType(to.GetType(), t.FullName);
            if (nt == null) continue;
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                var nf = nt.GetField(f.Name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (nf == null) continue;
                var v = f.GetValue(from);
                if (Carry(v, f.FieldType, nf.FieldType, map, old, out var nv)) { nf.SetValue(to, nv); n++; }
                else report.Notes.Add($"{t.Name}.{f.Name} not carried ({f.FieldType.Name} → {nf.FieldType.Name})");
            }
        }
        return n;
    }

    static Type FindType(Type t, string fullName)
    {
        for (; t != null; t = t.BaseType) if (t.FullName == fullName) return t;
        return null;
    }

    /// <summary>A value of the old field's type as a value of the new field's type, when that makes sense.</summary>
    static bool Carry(object v, Type oldType, Type newType, Dictionary<object, object> map, Assembly old, out object result)
    {
        result = null;
        if (v == null) return !newType.IsValueType || Nullable.GetUnderlyingType(newType) != null;
        if (map.TryGetValue(v, out var swapped)) { result = swapped; return newType.IsInstanceOfType(swapped); }
        if (oldType == newType && oldType.Assembly != old && v.GetType().Assembly != old) { result = v; return true; }
        if (newType.IsEnum && v.GetType().IsEnum)
        {
            string name = Enum.GetName(v.GetType(), v);
            if (name != null && Enum.IsDefined(newType, name)) { result = Enum.Parse(newType, name); return true; }
            result = Enum.ToObject(newType, Convert.ToInt64(v)); return true;
        }
        if (newType.IsInstanceOfType(v) && v.GetType().Assembly != old) { result = v; return true; }
        return false;
    }
}
