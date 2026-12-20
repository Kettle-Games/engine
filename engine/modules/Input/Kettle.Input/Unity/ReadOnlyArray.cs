using System.Collections;

namespace Kettle.InputSystem;

/// <summary>A read-only view of a list that a <c>foreach</c> walks without allocating (an <see cref="IReadOnlyList{T}"/>
/// property boxes its enumerator each time). As Unity's Input System hands out its controls and bindings.</summary>
public readonly struct ReadOnlyArray<T> : IReadOnlyList<T>
{
    readonly List<T> list;
    internal ReadOnlyArray(List<T> list) => this.list = list;

    public int Count => list?.Count ?? 0;
    public T this[int index] => list[index];
    public Enumerator GetEnumerator() => new(list);
    IEnumerator<T> IEnumerable<T>.GetEnumerator() => (list ?? []).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable<T>)this).GetEnumerator();

    public struct Enumerator
    {
        readonly List<T> list;
        int index;
        internal Enumerator(List<T> list) { this.list = list; index = -1; }
        public bool MoveNext() => list != null && ++index < list.Count;
        public readonly T Current => list[index];
    }
}
