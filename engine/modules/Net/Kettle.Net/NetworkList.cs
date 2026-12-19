using System.Collections;

namespace Kettle.Net;

/// <summary>One change to a <see cref="NetworkList{T}"/>, as Unity Netcode reports it.</summary>
public struct NetworkListEvent<T>
{
    public enum EventType : byte { Add, Insert, Remove, RemoveAt, Value, Clear, Full }
    public EventType Type;
    /// <summary>The value added, inserted, removed or set.</summary>
    public T Value;
    /// <summary>For <see cref="EventType.Value"/>: what was there.</summary>
    public T PreviousValue;
    public int Index;
}

/// <summary>
/// Unity Netcode's replicated list: a networked behaviour's field (<c>NetworkList&lt;int&gt; scores = new()</c>), written
/// by the host (or the owner, with <see cref="NetworkVariableWritePermission.Owner"/>) and seen by every machine.
/// Edits go as edits (add, insert, remove, set, clear), in order, and each machine hears
/// <see cref="OnListChanged"/> for each, the writer too; a player that joins gets the whole list, without events.
/// Once warm, edits allocate nothing.
/// </summary>
public sealed class NetworkList<T> : NetworkVariableBase, IEnumerable<T> where T : unmanaged, IEquatable<T>
{
    public delegate void OnListChangedDelegate(NetworkListEvent<T> changeEvent);
    public event OnListChangedDelegate OnListChanged;

    readonly List<T> list = new();
    readonly List<NetworkListEvent<T>> edits = new();

    public NetworkList() { }
    public NetworkList(IEnumerable<T> values = default, NetworkVariableReadPermission readPerm = NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission writePerm = NetworkVariableWritePermission.Server)
    {
        if (values != null) list.AddRange(values);
        ReadPerm = readPerm;
        WritePerm = writePerm;
    }

    public int Count => list.Count;

    public T this[int index]
    {
        get => list[index];
        set
        {
            if (!Writable()) return;
            var was = list[index];
            list[index] = value;
            Edited(new NetworkListEvent<T> { Type = NetworkListEvent<T>.EventType.Value, Index = index, Value = value, PreviousValue = was });
        }
    }

    public void Add(T item)
    {
        if (!Writable()) return;
        list.Add(item);
        Edited(new NetworkListEvent<T> { Type = NetworkListEvent<T>.EventType.Add, Index = list.Count - 1, Value = item });
    }

    public void Insert(int index, T item)
    {
        if (!Writable()) return;
        list.Insert(index, item);
        Edited(new NetworkListEvent<T> { Type = NetworkListEvent<T>.EventType.Insert, Index = index, Value = item });
    }

    public bool Remove(T item)
    {
        if (!Writable()) return false;
        int i = list.IndexOf(item);
        if (i < 0) return false;
        list.RemoveAt(i);
        Edited(new NetworkListEvent<T> { Type = NetworkListEvent<T>.EventType.Remove, Index = i, Value = item });
        return true;
    }

    public void RemoveAt(int index)
    {
        if (!Writable()) return;
        var was = list[index];
        list.RemoveAt(index);
        Edited(new NetworkListEvent<T> { Type = NetworkListEvent<T>.EventType.RemoveAt, Index = index, Value = was });
    }

    public void Clear()
    {
        if (!Writable()) return;
        list.Clear();
        Edited(new NetworkListEvent<T> { Type = NetworkListEvent<T>.EventType.Clear });
    }

    public bool Contains(T item) => list.Contains(item);
    public int IndexOf(T item) => list.IndexOf(item);
    public List<T>.Enumerator GetEnumerator() => list.GetEnumerator();
    IEnumerator<T> IEnumerable<T>.GetEnumerator() => list.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => list.GetEnumerator();

    /// <summary>Unity's: the list is torn down with its behaviour (nothing to free in Kettle).</summary>
    public void Dispose() { }

    bool Writable()
    {
        if (CanWrite) return true;
        Log.Warn($"{owner?.GetType().Name}.{name}: only {(WritePerm == NetworkVariableWritePermission.Owner ? "the object's owner" : "the host")} writes this network list");
        return false;
    }

    void Edited(in NetworkListEvent<T> e)
    {
        edits.Add(e);
        dirty = true;
        writer = -1;
        owner?.MarkDirty();
        OnListChanged?.Invoke(e);
    }

    // ---- on the wire ----

    internal override void Write(NetWriter w)
    {
        w.WriteInt(list.Count);
        foreach (var v in list) w.WriteUnmanaged(v);
    }

    /// <summary>The whole list (a joiner's first copy): no events, as in Unity.</summary>
    internal override void Read(NetReader r)
    {
        int n = r.ReadInt();
        list.Clear();
        for (int i = 0; i < n; i++) list.Add(r.ReadUnmanaged<T>());
    }

    internal override void WriteDelta(NetWriter w)
    {
        w.WriteInt(edits.Count);
        foreach (var e in edits)
        {
            w.WriteByte((byte)e.Type);
            w.WriteInt(e.Index);
            if (e.Type != NetworkListEvent<T>.EventType.Clear) w.WriteUnmanaged(e.Value);
        }
    }

    internal override void ReadDelta(NetReader r, bool pass)
    {
        int n = r.ReadInt();
        for (int k = 0; k < n; k++)
        {
            var e = new NetworkListEvent<T> { Type = (NetworkListEvent<T>.EventType)r.ReadByte(), Index = r.ReadInt() };
            if (e.Type != NetworkListEvent<T>.EventType.Clear) e.Value = r.ReadUnmanaged<T>();
            if (!Apply(ref e)) continue;
            if (pass) edits.Add(e);
            OnListChanged?.Invoke(e);
        }
    }

    bool Apply(ref NetworkListEvent<T> e)
    {
        switch (e.Type)
        {
            case NetworkListEvent<T>.EventType.Add: list.Add(e.Value); e.Index = list.Count - 1; return true;
            case NetworkListEvent<T>.EventType.Insert when e.Index >= 0 && e.Index <= list.Count: list.Insert(e.Index, e.Value); return true;
            case NetworkListEvent<T>.EventType.Remove or NetworkListEvent<T>.EventType.RemoveAt when e.Index >= 0 && e.Index < list.Count:
                list.RemoveAt(e.Index); return true;
            case NetworkListEvent<T>.EventType.Value when e.Index >= 0 && e.Index < list.Count:
                e.PreviousValue = list[e.Index]; list[e.Index] = e.Value; return true;
            case NetworkListEvent<T>.EventType.Clear: list.Clear(); return true;
            default: Log.Warn($"{owner?.GetType().Name}.{name}: an edit at {e.Index} of a list of {list.Count} was out of step (ignored)"); return false;
        }
    }

    internal override void Sent() => edits.Clear();

    public override string ToString() => $"[{string.Join(", ", list)}]";
}
