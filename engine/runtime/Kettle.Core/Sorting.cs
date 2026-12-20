using System.Runtime.InteropServices;

namespace Kettle;

/// <summary>A list sorted by a kept comparer without allocating. .NET's <c>List.Sort(IComparer)</c> wraps the comparer's
/// Compare in a new delegate on every call (Unity's Mono doesn't, so Unity code keeps comparers to sort each frame
/// for nothing: Bards' compass, day cycle and grass do). The converter sends those calls here.</summary>
public static class Sorting
{
    /// <summary>As <c>list.Sort(comparer)</c>, the comparer's delegate made once per comparer (per thread).</summary>
    public static void Sort<T>(List<T> list, IComparer<T> comparer)
    {
        if (list.Count < 2) return;
        CollectionsMarshal.AsSpan(list).Sort(Of(comparer));
    }

    static Comparison<T> Of<T>(IComparer<T> comparer)
    {
        comparer ??= Comparer<T>.Default;
        if (!ReferenceEquals(Kept<T>.comparer, comparer)) { Kept<T>.comparer = comparer; Kept<T>.compare = comparer.Compare; }
        return Kept<T>.compare;
    }

    static class Kept<T>
    {
        [ThreadStatic] internal static IComparer<T> comparer;
        [ThreadStatic] internal static Comparison<T> compare;
    }
}
