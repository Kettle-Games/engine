namespace Kettle;

/// <summary>A <c>foreach</c> over a list seen through its interface (<c>IReadOnlyList&lt;T&gt;</c>, <c>IList&lt;T&gt;</c>)
/// boxes the list's enumerator every time; walked by index it allocates nothing. The converter sends Unity games'
/// loops over such lists here.</summary>
public static class Lists
{
    public static Indexed<T> Each<T>(IReadOnlyList<T> list) => new(list, null);
    public static Indexed<T> Each<T>(IList<T> list) => new(null, list);

    public readonly struct Indexed<T>
    {
        readonly IReadOnlyList<T> read;
        readonly IList<T> write;
        internal Indexed(IReadOnlyList<T> read, IList<T> write) { this.read = read; this.write = write; }
        public Enumerator GetEnumerator() => new(read, write);

        public struct Enumerator
        {
            readonly IReadOnlyList<T> read;
            readonly IList<T> write;
            int index;
            internal Enumerator(IReadOnlyList<T> read, IList<T> write)
            {
                // as foreach does: a null list throws here, not later
                if (read == null && write == null) throw new NullReferenceException("foreach over a null list");
                this.read = read; this.write = write; index = -1;
            }
            public bool MoveNext() => ++index < (read != null ? read.Count : write.Count);
            public readonly T Current => read != null ? read[index] : write[index];
        }
    }
}
