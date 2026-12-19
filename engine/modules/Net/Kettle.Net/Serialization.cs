namespace Kettle.Net;

/// <summary>Unity Netcode's: a type that writes and reads itself, field by field, with the same calls both ways
/// (<c>serializer.SerializeValue(ref hp)</c>). It can be an RPC argument.</summary>
public interface INetworkSerializable
{
    void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter;
}

/// <summary>Unity Netcode's marker: an unmanaged struct sent as its bytes (Kettle sends every unmanaged value so).</summary>
public interface INetworkSerializeByMemcpy { }

/// <summary>Which way a <see cref="BufferSerializer{T}"/> goes.</summary>
public interface IReaderWriter
{
    bool IsReader { get; }
    bool IsWriter { get; }
}

public readonly struct BufferSerializerWriter : IReaderWriter
{
    internal readonly NetWriter Writer;
    public BufferSerializerWriter(NetWriter writer) { Writer = writer; }
    public bool IsReader => false;
    public bool IsWriter => true;
}

public readonly struct BufferSerializerReader : IReaderWriter
{
    internal readonly NetReader Reader;
    public BufferSerializerReader(NetReader reader) { Reader = reader; }
    public bool IsReader => true;
    public bool IsWriter => false;
}

/// <summary>Handed to <see cref="INetworkSerializable.NetworkSerialize{T}"/>: each SerializeValue writes the value
/// (sending) or reads into it (receiving). Unmanaged values (numbers, enums, vectors, fixed strings) go as their
/// bytes, strings as UTF-8, arrays with their length. Nothing allocates but a received string or array.</summary>
public readonly struct BufferSerializer<TReaderWriter> where TReaderWriter : IReaderWriter
{
    readonly NetWriter w;
    readonly NetReader r;

    public BufferSerializer(TReaderWriter implementation)
    {
        w = implementation is BufferSerializerWriter bw ? bw.Writer : null;
        r = implementation is BufferSerializerReader br ? br.Reader : null;
    }

    public bool IsReader => r != null;
    public bool IsWriter => w != null;

    public void SerializeValue<T>(ref T value) where T : unmanaged
    {
        if (w != null) w.WriteUnmanaged(value);
        else value = r.ReadUnmanaged<T>();
    }

    public void SerializeValue(ref string s, bool oneByteChars = false)
    {
        if (w != null) w.Arg(s);
        else r.Arg(out s);
    }

    public void SerializeValue<T>(ref T[] array) where T : unmanaged
    {
        if (w != null) w.Arg(array);
        else r.Arg(out array);
    }

    public void SerializeValue<T>(ref T value, RpcArgs.Serializable _ = default) where T : INetworkSerializable, new() => SerializeNetworkSerializable(ref value);

    public void SerializeNetworkSerializable<T>(ref T value) where T : INetworkSerializable, new()
    {
        if (w == null) value ??= new T();
        value.NetworkSerialize(this);
    }

    /// <summary>Unity's room check before unchecked writes: Kettle's buffers grow, so there's always room.</summary>
    public bool PreCheck(int amount) => true;
    public void SerializeValuePreChecked<T>(ref T value) where T : unmanaged => SerializeValue(ref value);
}
