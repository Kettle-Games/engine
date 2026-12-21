using System.Text;
using System.Threading;

namespace Kettle.Platform;

/// <summary>Counts of native things alive (GPU textures, physics worlds, audio outputs, ...) for the leak report at
/// exit (Godot study L21): each owner counts itself made and freed, and <see cref="Report"/> names what is still
/// alive. Checks compare the counts before and after each check, so a leak fails the check that made it. Making and
/// freeing is one interlocked add, nothing allocated.</summary>
public static class Leaks
{
    public sealed class Kind
    {
        public readonly string Name;   // singular: "GPU texture"
        long live;
        internal Kind(string name) { Name = name; }
        public long Live => Interlocked.Read(ref live);
        public void Made() => Interlocked.Increment(ref live);
        public void Freed() => Interlocked.Decrement(ref live);
    }

    static readonly List<Kind> kinds = new();
    static readonly List<(string what, WeakReference gone)> unloading = new();

    /// <summary>The kind called <paramref name="name"/> (singular), made once and kept in a static field by its owner.</summary>
    public static Kind Of(string name)
    {
        lock (kinds)
        {
            foreach (var k in kinds) if (k.Name == name) return k;
            var n = new Kind(name);
            kinds.Add(n);
            return n;
        }
    }

    /// <summary>Something unloaded that the GC should take (a collectible script context): reported if it's still
    /// alive at <see cref="Report"/> after a full collection.</summary>
    public static void Unloading(string what, WeakReference gone)
    {
        lock (unloading) unloading.Add((what, gone));
    }

    /// <summary>The live count of every kind, in <see cref="Kinds"/> order (for before/after comparisons).</summary>
    public static long[] Counts()
    {
        lock (kinds)
        {
            var c = new long[kinds.Count];
            for (int i = 0; i < c.Length; i++) c[i] = kinds[i].Live;
            return c;
        }
    }

    /// <summary>What is alive now beyond <paramref name="before"/> (from <see cref="Counts"/>): "2 GPU textures,
    /// 1 physics world", or null when nothing is. Kinds named in <paramref name="except"/> aren't reported (a check
    /// that keeps something on purpose for the checks after it).</summary>
    public static string Since(long[] before, string[] except = null)
    {
        StringBuilder sb = null;
        lock (kinds)
            for (int i = 0; i < kinds.Count; i++)
            {
                long n = kinds[i].Live - (before != null && i < before.Length ? before[i] : 0);
                if (n <= 0 || (except != null && Array.IndexOf(except, kinds[i].Name) >= 0)) continue;
                (sb ??= new()).Append(sb.Length > 0 ? ", " : "").Append(n).Append(' ').Append(kinds[i].Name).Append(n == 1 ? "" : "s");
            }
        return sb?.ToString();
    }

    /// <summary>The leak report: everything still alive, and unloaded script contexts something still holds (after a
    /// full collection). Null when nothing leaked. Call it at exit, after the owners are disposed.</summary>
    public static string Report()
    {
        string alive = Since(null);
        List<string> held = null;
        lock (unloading)
            if (unloading.Count > 0)
            {
                for (int i = 0; i < 4 && unloading.Exists(u => u.gone.IsAlive); i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
                foreach (var (what, gone) in unloading) if (gone.IsAlive) (held ??= new()).Add(what);
                unloading.RemoveAll(u => !u.gone.IsAlive);
            }
        if (alive == null && held == null) return null;
        var sb = new StringBuilder();
        if (alive != null) sb.Append("still alive: ").Append(alive);
        if (held != null) sb.Append(sb.Length > 0 ? "; " : "").Append("unloaded but still held: ").Append(string.Join(", ", held));
        return sb.ToString();
    }
}
