using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Kettle;

/// <summary>What a hot swap did. <see cref="ToString"/> is its one line; <see cref="Details"/> says what happened to
/// each value it couldn't simply carry.</summary>
public sealed class SwapReport
{
    public int Swapped, Removed, FieldsCopied, Kept, Revived;
    /// <summary>Statics carried to the new code; delegates rebound to it; values of fields that no longer fit, kept as
    /// data on their objects; such values given back to a field that returned.</summary>
    public int StaticsCarried, Rebound, Parked, Restored;
    /// <summary>A hot reload that patched method bodies in place (<see cref="Patched"/> of them): nothing swapped,
    /// every object, field and static as it was.</summary>
    public bool InPlace;
    public int Patched, AddedMethods, AddedTypes, AddedFields;
    public readonly List<string> Notes = new();
    /// <summary>What couldn't be carried and is gone (a coroutine, a handler whose method is gone...), one entry each.</summary>
    public readonly List<string> Dropped = new();
    /// <summary>Each value kept as data, restored or dropped, with where it was: for a verbose log.</summary>
    public readonly List<string> Details = new();

    public void Drop(string what) => Dropped.Add(what);

    public override string ToString() => InPlace
        ? (Patched + AddedMethods + AddedTypes + AddedFields == 0 ? "nothing that runs changed"
            : string.Join(", ", new[]
              {
                  Patched > 0 ? $"{Patched} method{S(Patched)} patched in place" : null,
                  AddedMethods > 0 ? $"{AddedMethods} method{S(AddedMethods)} added" : null,
                  AddedTypes > 0 ? $"{AddedTypes} type{S(AddedTypes)} added" : null,
                  AddedFields > 0 ? $"{AddedFields} field{S(AddedFields)} added" : null,
              }.Where(x => x != null)) + ", every object kept")
        : $"{Swapped} behaviour{S(Swapped)} swapped; carried {FieldsCopied} field{S(FieldsCopied)}, {StaticsCarried} static{S(StaticsCarried)}" +
          (Rebound > 0 ? $", {Rebound} handler{S(Rebound)}" : "") +
          (Parked > 0 ? $"; {Parked} value{S(Parked)} kept as data (their field no longer fits)" : "") +
          (Restored > 0 ? $"; {Restored} restored" : "") +
          (Removed > 0 ? $"; {Removed} removed (their type is gone)" : "") +
          (Kept > 0 ? $"; {Kept} behaviour{S(Kept)} kept as data (their type is gone; their fields wait for it)" : "") +
          (Revived > 0 ? $"; {Revived} back (their type returned)" : "") +
          (Dropped.Count > 0 ? $"; dropped {Dropped.Count}: {Grouped()}" : "") +
          (Notes.Count > 0 ? "; " + string.Join("; ", Notes) : "");

    static string S(int n) => n == 1 ? "" : "s";

    string Grouped()
    {
        var groups = Dropped.GroupBy(d => d).OrderByDescending(g => g.Count()).ToList();
        var shown = groups.Take(3).Select(g => g.Count() > 1 ? $"{g.Count()}× {g.Key}" : g.Key);
        return string.Join(", ", shown) + (groups.Count > 3 ? $" and {groups.Count - 3} more" : "");
    }
}

public sealed partial class Runtime
{
    /// <summary>Hot reload (the editor only): every live behaviour and the Game whose type comes from
    /// <paramref name="from"/> is replaced by an instance of the same-named type in <paramref name="to"/>. The rule:
    /// <list type="bullet">
    /// <item>the old behaviours get OnDisable first, the new ones OnEnable after (then <c>OnReloaded</c>); Awake and
    /// Start don't run again;</item>
    /// <item>every field is carried by name, public or private; the game's own objects, structs and collections are
    /// rebuilt deeply on the new code, shared references kept shared (see <see cref="Carrier"/>);</item>
    /// <item>with <paramref name="carryStatics"/>, so are the statics (Play's fresh load leaves them as the code sets
    /// them);</item>
    /// <item>delegates are rebound to the same-named method, on the game's fields, the engine's objects and its static
    /// events; a coroutine stops (OnEnable or OnReloaded can start it again);</item>
    /// <item>a value whose field no longer fits is kept as data on its object, and comes back when a later swap has the
    /// field again;</item>
    /// <item>a behaviour whose type is gone is kept as data (a <see cref="DataComponent"/> holding its fields' values,
    /// saved and shown as missing, never lost), and comes back, its fields set, Awake, OnEnable and Start run, once a
    /// later swap has its type again.</item>
    /// </list>
    /// Afterwards nothing here refers to <paramref name="from"/>, so its load context can be collected.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "editor only: game assemblies loaded from the compiler")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "editor only")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "editor only")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "editor only")]
    public SwapReport HotSwap(Assembly from, Assembly to, bool carryStatics = true)
    {
        var report = new SwapReport();
        // 0. the old behaviours switch off first (unsubscribing, as Unity's domain reload has them do)
        if (from != null)
            foreach (var s in Scenes.ToList())
                foreach (var e in s.Entities.ToList())   // an OnDisable may make or destroy objects
                    foreach (var b in e.components.ToList())
                        if (b.GetType().Assembly == from) s.ReloadDisable(b);
        Types.Forget(from);
        Types.Register(to);

        // 1. a new instance for every old one (fields are copied once all exist, so references can be remapped)
        var map = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
        var revived = new List<(Behaviour b, ComponentData saved)>();
        foreach (var s in Scenes)
            foreach (var e in s.Entities)
                foreach (var b in e.components)
                {
                    if (b is DataComponent d)
                    {
                        // a component whose type was missing: back with the new code if it has the type
                        if (Types.Get(d.typeName) is { } back && back.Type.Assembly == to && TryCreate(back) is { } nb)
                        {
                            map[d] = nb;
                            var saved = new ComponentData { Id = d.componentId, Type = d.typeName, Name = d.componentName };
                            saved.Fields.AddRange(d.fields);
                            revived.Add((nb, saved));
                        }
                        continue;
                    }
                    if (from == null || b.GetType().Assembly != from) continue;
                    var ct = Types.Get(b.type?.Name ?? b.GetType().Name);
                    var made = ct == null || ct.Type.Assembly != to ? null : TryCreate(ct);
                    if (made == null)
                    {
                        // its type can't be made any more, or is gone (renamed, deleted, or its file left out): its values are kept, not lost
                        var keep = new DataComponent { typeName = b.TypeName };
                        if (b.type != null) foreach (var f in b.type.Fields) keep.fields.Add(new(f.Name, f.Get(b)));
                        map[b] = keep;
                        report.Kept++;
                        continue;
                    }
                    map[b] = made;
                }
        if (Game != null && Game.GetType().Assembly == from)
        {
            var t = to.GetType(Game.GetType().FullName!);
            if (t != null && typeof(Game).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null) map[Game] = Activator.CreateInstance(t);
            else report.Notes.Add($"game class {Game.GetType().Name} is gone; the game runs without it");
        }
        var placed = map.ToList();   // the scenes' behaviours and the game (the carrier adds the objects it rebuilds)

        // 2. fields across (the game's own objects rebuilt deeply), statics, and the engine's objects that hold them
        var carrier = new Carrier(from, to, map, report, parkedValues);
        var swapped = new List<Behaviour>();
        global::System.Threading.Monitor.Enter(map);   // a task the carrier follows converts its result once the swap is done
        try
        {
            var clock = global::System.Diagnostics.Stopwatch.StartNew();
            foreach (var (o, n) in placed)
                try { carrier.CopyFields(o, n, gameOnly: true); }
                catch (Exception e) { Error($"{n.GetType().Name}: not every value came across to the new code: {e.GetType().Name}: {e.Message}", e); }
            double fields = clock.Elapsed.TotalMilliseconds;
            if (carryStatics && from != null)
                try { carrier.CarryStatics(); }
                catch (Exception e) { Error($"not every static came across to the new code: {e.GetType().Name}: {e.Message}", e); }
            double statics = clock.Elapsed.TotalMilliseconds;
            if (from != null)
            {
                foreach (var s in Scenes)
                    foreach (var e in s.Entities)
                        foreach (var b in e.components)
                            if (b is not DataComponent && b.GetType().Assembly != from && !map.ContainsKey(b)) carrier.FixFields(b, 0);
                RemapAssets(carrier);
            }
            report.Details.Add(global::System.FormattableString.Invariant(
                $"took {fields:0} ms for {placed.Count} objects' fields, {statics - fields:0} ms for statics, {clock.Elapsed.TotalMilliseconds - statics:0} ms for the engine's objects and assets"));

            // 3. the new instances take the old ones' places
            foreach (var s in Scenes) s.Swap(map, report);
            foreach (var (o, n) in placed)
            {
                if (o is not Behaviour ob || n is not Behaviour nb) continue;
                nb.entity = ob.entity; nb.componentId = ob.componentId; nb.componentName = ob.componentName;
                nb.type = nb is DataComponent ? null : Types.Of(nb.GetType());
                nb.order = nb.type?.Order ?? 0; nb.seq = ob.seq;
                nb.started = ob.started; nb.awake = ob.awake; nb.destroyed = ob.destroyed; nb.enabledInHierarchy = ob.enabledInHierarchy;
                nb.faulted = false;   // new code gets another chance
                nb.SetEnabledQuietly(ob.enabled);
                if (nb is not DataComponent && ob is not DataComponent) { report.Swapped++; swapped.Add(nb); }
            }
            foreach (var s in Scenes) s.Resort();
            foreach (var (b, saved) in revived) { b.scene.Revive(b, saved); report.Revived++; }
            foreach (var s in Scenes) s.EndFrame();
            if (Game != null && map.TryGetValue(Game, out var g)) { Game = (Game)g; Game.runtime = this; }
            else if (Game != null && Game.GetType().Assembly == from) Game = null;

            // the old code's handlers on the engine's static events: rebound to the new code, or let go
            if (from != null)
            {
                ScriptHandlers.Rebinding = d => carrier.Rebind(d, d.GetType());
                try { ScriptHandlers.Forget(from); }
                finally { ScriptHandlers.Rebinding = null; }
            }
        }
        finally { global::System.Threading.Monitor.Exit(map); }

        WatchStatics(to);
        Problems.RemoveAll(p => p.Contains(" threw in "));

        // 4. the new behaviours switch on, then OnReloaded, new code first time through
        foreach (var b in swapped) b.scene?.ReloadEnable(b);
        foreach (var (_, n) in placed)
        {
            try
            {
                if (n is Behaviour b && !b.destroyed && b is not DataComponent) b.OnReloaded();
                else if (n is Game game) game.OnReloaded();
            }
            catch (Exception e) { Warn($"{n.GetType().Name}.OnReloaded threw {e.GetType().Name}: {e.Message}"); }
        }
        return report;
    }

    /// <summary>Values of fields that no longer fit their object's new code, kept for a later swap (see
    /// <see cref="Carrier"/>).</summary>
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Dictionary<string, object>> parkedValues = new();

    /// <summary>Loaded data assets of the old code's types: their new code's copies take their places in the cache.</summary>
    void RemapAssets(Carrier carrier)
    {
        lock (assetsLock)
        {
            var moves = new List<((string, Type) key, object value)>();
            foreach (var (key, value) in assets)
                if (carrier.Mentions(key.Item2) || (value != null && carrier.Mentions(value.GetType()))) moves.Add((key, value));
            foreach (var ((path, type), value) in moves)
            {
                assets.Remove((path, type));
                var nt = carrier.MapType(type);
                if (nt != null && carrier.Convert(value, nt, out var nv)) assets[(path, nt)] = nv;
            }
        }
    }
}
