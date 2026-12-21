using System.Reflection;

namespace Kettle.Shells;

/// <summary>Every shell there is, found rather than listed: each <c>Kettle.Shell.*.dll</c> beside the program (the
/// editor and the checks reference every <c>shells/*/Kettle.Shell.*</c> project by a wildcard), and in it each public
/// <see cref="IShell"/> made from the kernel alone. Its name is the class's without "Shell", lower case
/// (<c>DirectorShell</c> is "director"): what <c>shell NAME</c> and <c>--shell NAME</c> take. So a new shell is one
/// folder: nothing else lists it (docs/Shells.md).</summary>
public static class ShellCatalog
{
    static List<(string Name, Type Type)> found;

    /// <summary>The shells, by name.</summary>
    public static IReadOnlyList<(string Name, Type Type)> All => found ??= Find();

    /// <summary>The shells' names, in order.</summary>
    public static IEnumerable<string> Names => All.Select(s => s.Name);

    /// <summary>A new shell by name over the kernel, or null for no such shell.</summary>
    public static IShell Make(string name, Kettle.Kernel.Kernel k)
    {
        foreach (var (n, t) in All)
            if (n.Equals(name, StringComparison.OrdinalIgnoreCase)) return (IShell)Activator.CreateInstance(t, k);
        return null;
    }

    /// <summary>One of each shell over the kernel (checks that every shell must pass).</summary>
    public static IEnumerable<IShell> Each(Kettle.Kernel.Kernel k) => All.Select(s => (IShell)Activator.CreateInstance(s.Type, k));

    static List<(string, Type)> Find()
    {
        var list = new List<(string, Type)>();
        var seen = new HashSet<Type>();
        foreach (var dll in Directory.GetFiles(AppContext.BaseDirectory, "Kettle.Shell.*.dll"))
        {
            Assembly a;
            try { a = Assembly.Load(AssemblyName.GetAssemblyName(dll)); }
            catch (Exception e) when (e is BadImageFormatException or FileLoadException or FileNotFoundException)
            { Log.Warn($"shell assembly {Path.GetFileName(dll)} not loaded: {e.Message}"); continue; }
            foreach (var t in a.GetExportedTypes())
            {
                if (t.IsAbstract || !typeof(IShell).IsAssignableFrom(t) || t.GetConstructor(new[] { typeof(Kettle.Kernel.Kernel) }) == null || !seen.Add(t)) continue;
                string n = t.Name.EndsWith("Shell", StringComparison.Ordinal) ? t.Name[..^5] : t.Name;
                list.Add((n.ToLowerInvariant(), t));
            }
        }
        list.Sort((x, y) => string.CompareOrdinal(x.Item1, y.Item1));
        return list;
    }
}
