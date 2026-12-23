using System.Reflection;

namespace Kettle;

/// <summary>Static events game scripts subscribe to (<c>Application.focusChanged</c>, <c>SceneManager.sceneLoaded</c>,
/// ...) outlive the scripts: a handler left in one keeps its object, and through it the scripts' whole assembly,
/// alive after the game is done (the leak report's "unloaded but still held"), and would call code that's gone. Each
/// owner of such events registers how to take a script assembly's handlers out (in its static constructor, which runs
/// before the first subscription); <see cref="Forget"/> does it for every owner. Unity starts its statics over at a
/// domain reload; Kettle forgets the scripts' handlers when a runtime is disposed or a script host lets go of its
/// assembly.</summary>
public static class ScriptHandlers
{
    static readonly List<Action<Assembly>> owners = new();

    /// <summary>An owner of static events: <paramref name="forget"/> takes the handlers from an assembly (null: from
    /// every collectible one) out of each of its events, with <see cref="Without"/>.</summary>
    public static void Owner(Action<Assembly> forget) { lock (owners) owners.Add(forget); }

    /// <summary>Takes the handlers from <paramref name="scripts"/> (null: from every collectible assembly, i.e. every
    /// game script loaded for hot reload) out of every registered static event.</summary>
    public static void Forget(Assembly scripts = null)
    {
        Action<Assembly>[] all;
        lock (owners) all = owners.ToArray();
        foreach (var f in all) f(scripts);
    }

    static readonly List<Action> caches = new();

    /// <summary>A cache of what reflection says about types: <paramref name="clear"/> empties it once a type is patched as
    /// it runs (a field or a method added), so it's read again. Keep types in one weakly (a ConditionalWeakTable), or
    /// it holds the scripts' assembly for ever.</summary>
    public static void Cache(Action clear) { lock (caches) caches.Add(clear); }

    internal static void ClearCaches() { lock (caches) foreach (var c in caches) c(); }

    /// <summary><paramref name="d"/> without the handlers whose method or target comes from <paramref name="scripts"/>
    /// (null: from any collectible assembly).</summary>
    public static T Without<T>(T d, Assembly scripts) where T : Delegate
    {
        if (d == null) return null;
        Delegate left = d;
        foreach (var h in d.GetInvocationList())
            if (From(h.Method.Module.Assembly, scripts) || (h.Target != null && From(h.Target.GetType().Assembly, scripts)))
            {
                left = Delegate.Remove(left, h);
                if (Rebinding?.Invoke(h) is { } moved) left = Delegate.Combine(left, moved);
            }
        return (T)left;
    }

    /// <summary>Set during a hot swap: a handler from the old scripts is replaced by what this gives (the same-named
    /// method on the new code), or taken out when it gives null.</summary>
    internal static Func<Delegate, Delegate> Rebinding;

    static bool From(Assembly a, Assembly scripts) => scripts != null ? a == scripts : a.IsCollectible;
}
