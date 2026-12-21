using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Kettle;

public sealed partial class Runtime
{
    /// <summary>A hot reload patch added fields to the running scripts' types (each by its type's full name). The
    /// runtime adds them to objects already made, set to zero; this reads the types' fields again (the inspector and
    /// saving see the new ones) and gives each live behaviour, the Game and each loaded data asset the value an
    /// initialized field's initializer gives a new object, as if it had been there from the start. Returns how many
    /// objects got values.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "editor only: hot reload")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "editor only: hot reload")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "editor only: hot reload")]
    public int FieldsAdded(Assembly scripts, IEnumerable<(string Type, string Field, bool Initialized)> added)
    {
        int given = 0;
        foreach (var group in added.GroupBy(a => a.Type))
        {
            var type = scripts.GetType(group.Key);
            if (type == null) continue;
            Types.Refresh(type);
            var initialized = group.Where(a => a.Initialized)
                .Select(a => type.GetField(a.Field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                .Where(f => f != null).ToArray();
            foreach (var s in Scenes)
                foreach (var e in s.Entities)
                    foreach (var b in e.components)
                    {
                        if (!type.IsInstanceOfType(b)) continue;
                        b.type = Types.Of(b.GetType()) ?? b.type;
                        if (initialized.Length > 0 && Initial(b, () => b.type?.Create(), initialized)) given++;
                    }
            if (initialized.Length == 0) continue;
            if (Game != null && type.IsInstanceOfType(Game) && Initial(Game, () => Activator.CreateInstance(Game.GetType(), nonPublic: true), initialized)) given++;
            List<object> loaded;
            lock (assetsLock) loaded = assets.Values.Where(type.IsInstanceOfType).Distinct(ReferenceEqualityComparer.Instance).ToList();
            foreach (var a in loaded) if (Initial(a, () => Activator.CreateInstance(a.GetType(), nonPublic: true), initialized)) given++;
        }
        return given;
    }

    /// <summary>Copies the initialized fields from a new object of the same type, whose constructor now sets them.</summary>
    bool Initial(object into, Func<object> make, FieldInfo[] fields)
    {
        object fresh;
        try { fresh = make(); }
        catch (Exception e) when (e is TargetInvocationException or MissingMethodException or MemberAccessException)
        {
            Warn($"{into.GetType().Name}: a new field's value couldn't be made ({e.GetBaseException().Message}); it starts at zero");
            return false;
        }
        if (fresh == null) return false;
        foreach (var f in fields) f.SetValue(into, f.GetValue(fresh));
        return true;
    }
}
