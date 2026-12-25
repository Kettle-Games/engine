using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Kettle.Net;

/// <summary>Who an <see cref="RpcAttribute"/> method runs on (Unity Netcode's meanings, client-server: the host is
/// the server and the authority).</summary>
public enum SendTo : byte { Owner, NotOwner, Server, NotServer, Me, NotMe, Everyone, ClientsAndHost, Authority, NotAuthority, SpecifiedInParams }

/// <summary>Reliable: arrives, in order. Unreliable: may be lost or come out of order (for what's sent often).</summary>
public enum RpcDelivery : byte { Reliable = 0, Unreliable }

/// <summary>
/// Unity Netcode's universal RPC: <c>[Rpc(SendTo.Server)] void OpenGateRpc(int gate, RpcParams p = default)</c>.
/// Calling the method sends it to its targets, and runs its body on this machine only when this machine is one of
/// them (at once, as Unity does). Arguments may be unmanaged values (numbers, enums, vectors, fixed strings),
/// strings, arrays of unmanaged values and <see cref="INetworkSerializable"/>s; an <see cref="RpcParams"/> last
/// tells the body who sent it. Kettle can't post-process compiled code as Unity does, so the converter gives each
/// such method a first line, <c>if (!__RpcSend(__RpcBegin(nameof(M))?.Arg(a).Arg(b), ref p)) return;</c>, and a
/// static <c>__Rpc_M(NetworkBehaviour, NetReader, ulong)</c> that reads the arguments and calls it on arrival (a
/// script written for Kettle can write both by hand). Anyone may call one unless
/// <see cref="RequireOwnership"/>. Without a session the body runs here when this machine would be a target
/// (offline it is the host, the owner and everyone).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public class RpcAttribute : Attribute
{
    public RpcDelivery Delivery = RpcDelivery.Reliable;
    /// <summary>Only the object's owner may call it (the host refuses anyone else's).</summary>
    public bool RequireOwnership;
    /// <summary>Unity's: run the local call next frame. Kettle runs it at once.</summary>
    public bool DeferLocal;
    public bool AllowTargetOverride;
    public SendTo Target { get; }
    public RpcAttribute(SendTo target) { Target = target; }
}

/// <summary>Targets for <see cref="SendTo.SpecifiedInParams"/> (the fixed kinds).</summary>
public sealed class BaseRpcTarget
{
    internal readonly SendTo Kind;
    internal BaseRpcTarget(SendTo kind) { Kind = kind; }
}

public static class RpcTarget
{
    public static readonly BaseRpcTarget Everyone = new(SendTo.Everyone);
    public static readonly BaseRpcTarget Owner = new(SendTo.Owner);
    public static readonly BaseRpcTarget NotOwner = new(SendTo.NotOwner);
    public static readonly BaseRpcTarget Server = new(SendTo.Server);
    public static readonly BaseRpcTarget NotServer = new(SendTo.NotServer);
    public static readonly BaseRpcTarget Me = new(SendTo.Me);
    public static readonly BaseRpcTarget NotMe = new(SendTo.NotMe);
    public static readonly BaseRpcTarget ClientsAndHost = new(SendTo.ClientsAndHost);
    public static readonly BaseRpcTarget Authority = new(SendTo.Authority);
    public static readonly BaseRpcTarget NotAuthority = new(SendTo.NotAuthority);
}

public struct RpcSendParams
{
    /// <summary>Where it goes when the method says <see cref="SendTo.SpecifiedInParams"/>.</summary>
    public BaseRpcTarget Target;
}

public struct RpcReceiveParams
{
    /// <summary>The client that called it.</summary>
    public ulong SenderClientId;
}

/// <summary>An RPC method's optional last parameter: the target when it's chosen at the call
/// (<see cref="SendTo.SpecifiedInParams"/>), and, in the body, who sent it.</summary>
public struct RpcParams
{
    public RpcSendParams Send;
    public RpcReceiveParams Receive;
    public static implicit operator RpcParams(RpcSendParams send) => new() { Send = send };
    public static implicit operator RpcParams(BaseRpcTarget target) => new() { Send = new RpcSendParams { Target = target } };
    public static implicit operator RpcParams(RpcReceiveParams receive) => new() { Receive = receive };
}

/// <summary>Reads an RPC's arguments and calls it (made per method by the converter: <c>__Rpc_Name</c>).</summary>
public delegate void RpcReceiver(NetworkBehaviour self, NetReader args, ulong sender);

/// <summary>One [Rpc] method of a behaviour type: found by its name's hash, the same on every machine.</summary>
sealed class RpcInfo
{
    public string Name;
    public uint Hash;
    public SendTo Target;
    public RpcDelivery Delivery;
    public bool RequireOwnership, AllowTargetOverride;
    public RpcReceiver Receive;
}

static class RpcTable
{
    sealed class Table
    {
        public readonly Dictionary<string, RpcInfo> ByName = new(StringComparer.Ordinal);
        public readonly Dictionary<uint, RpcInfo> ByHash = new();
    }

    // weak: a script's type kept here would keep its whole assembly after a reload
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, Table> tables = new();
    static RpcTable() => ScriptHandlers.Cache(tables.Clear);

    public static RpcInfo Find(Type type, string name) { var t = Of(type); lock (t) return t.ByName.GetValueOrDefault(name); }
    public static RpcInfo Find(Type type, uint hash) { var t = Of(type); lock (t) return t.ByHash.GetValueOrDefault(hash); }

    /// <summary>FNV-1a of the method's name.</summary>
    public static uint Hash(string name)
    {
        uint h = 2166136261;
        foreach (char c in name) { h ^= c; h *= 16777619; }
        return h;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "a game's scripts are kept whole in the player (TrimmerRootAssembly), so their methods are there")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "as above, for base classes")]
    static Table Of(Type type)
    {
        lock (tables)
        {
            if (tables.TryGetValue(type, out var had)) return had;
            var t = new Table();
            for (var at = type; at != null && at != typeof(NetworkBehaviour); at = at.BaseType)
                foreach (var m in at.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    var a = m.GetCustomAttribute<RpcAttribute>();
                    if (a == null || t.ByName.ContainsKey(m.Name)) continue;
                    var receiver = at.GetMethod("__Rpc_" + m.Name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    var info = new RpcInfo
                    {
                        Name = m.Name,
                        Hash = Hash(m.Name),
                        Target = a.Target,
                        Delivery = a.Delivery,
                        RequireOwnership = a.RequireOwnership,
                        AllowTargetOverride = a.AllowTargetOverride,
                        Receive = receiver?.CreateDelegate<RpcReceiver>(),
                    };
                    if (info.Receive == null) Log.Warn($"{type.Name}.{m.Name}: an [Rpc] method without its __Rpc_{m.Name} receiver runs only where it's called (convert the script again)");
                    if (t.ByHash.TryGetValue(info.Hash, out var clash)) { Log.Warn($"{type.Name}: RPCs {clash.Name} and {m.Name} share a hash; {m.Name} is left local"); continue; }
                    t.ByName[m.Name] = info;
                    t.ByHash[info.Hash] = info;
                }
            tables.AddOrUpdate(type, t);
            return t;
        }
    }

    /// <summary>Whether <paramref name="client"/> is one of a call's targets (made by <paramref name="caller"/>).</summary>
    public static bool Includes(SendTo target, int client, int caller, int owner) => target switch
    {
        SendTo.Server or SendTo.Authority => client == NetworkSession.ServerClientId,
        SendTo.NotServer or SendTo.NotAuthority => client != NetworkSession.ServerClientId,
        SendTo.Owner => client == owner,
        SendTo.NotOwner => client != owner,
        SendTo.Me => client == caller,
        SendTo.NotMe => client != caller,
        SendTo.Everyone or SendTo.ClientsAndHost => true,
        _ => false,
    };
}

public abstract partial class NetworkBehaviour
{
    enum RpcPass : byte { None, Inbound, Offline, Send }
    RpcPass rpcPass;
    bool rpcInbound;
    RpcInfo rpcPending;

    /// <summary>An [Rpc] method's first step (the converter writes the call): a writer for its arguments when they're
    /// to be sent, else null.</summary>
    protected NetWriter __RpcBegin(string name)
    {
        if (rpcInbound) { rpcInbound = false; rpcPass = RpcPass.Inbound; rpcPending = null; return null; }
        rpcPending = RpcTable.Find(GetType(), name);
        var s = NetworkObject?.session;
        if (rpcPending == null || s == null || !s.IsConnected || !IsSpawned) { rpcPass = RpcPass.Offline; return null; }
        rpcPass = RpcPass.Send;
        return s.BeginCall(this, rpcPending);
    }

    /// <summary>An [Rpc] method's second step: sends the call; true when the body runs on this machine.</summary>
    protected bool __RpcSend(NetWriter args)
    {
        var p = default(RpcParams);
        return __RpcSend(args, ref p);
    }

    /// <summary>As above, for a method with an <see cref="RpcParams"/>: in the body it says who called.</summary>
    protected bool __RpcSend(NetWriter args, ref RpcParams p)
    {
        var pass = rpcPass;
        var info = rpcPending;
        rpcPass = RpcPass.None;
        rpcPending = null;
        switch (pass)
        {
            case RpcPass.Inbound:
                return true;
            case RpcPass.Send:
                return NetworkObject.session.EndCall(this, info, args, TargetOf(info, p), ref p);
            case RpcPass.Offline:
                if (info == null) return true;
                if (info.RequireOwnership && !IsOwner) { Log.Warn($"{GetType().Name}.{info.Name}: only the object's owner calls it"); return false; }
                // offline this machine is the host, the owner and everyone
                int me = NetworkObject?.session?.LocalClientId ?? NetworkSession.ServerClientId;
                bool here = TargetOf(info, p) is not (SendTo.NotMe or SendTo.NotServer or SendTo.NotOwner or SendTo.NotAuthority);
                if (here) p.Receive.SenderClientId = (ulong)me;
                return here;
            default:
                return true;
        }
    }

    /// <summary>The method's target, or the call's own where the method allows it.</summary>
    static SendTo TargetOf(RpcInfo info, in RpcParams p) =>
        p.Send.Target != null && (info.Target == SendTo.SpecifiedInParams || info.AllowTargetOverride) ? p.Send.Target.Kind
        : info.Target == SendTo.SpecifiedInParams ? SendTo.Everyone : info.Target;

    /// <summary>A call that arrived: runs the method (its first step lets the body run).</summary>
    internal void Receive(RpcInfo info, NetReader args, int sender)
    {
        if (info.Receive == null) return;
        rpcInbound = true;
        try { info.Receive(this, args, (ulong)sender); }
        catch (Exception e) { Log.Error($"{GetType().Name}.{info.Name} threw: {e.Message}"); }
        finally { rpcInbound = false; rpcPass = RpcPass.None; }
    }
}

/// <summary>Writes and reads RPC arguments (what the converter's RPC code calls). Unmanaged values go as their bytes,
/// strings as UTF-8, arrays with their length, <see cref="INetworkSerializable"/>s by their own NetworkSerialize.</summary>
public static class RpcArgs
{
    /// <summary>Picks the <see cref="INetworkSerializable"/> overloads (never passed).</summary>
    public struct Serializable { }

    public static NetWriter Arg<T>(this NetWriter w, T value) where T : unmanaged { w.WriteUnmanaged(value); return w; }
    public static NetWriter Arg(this NetWriter w, string value) { w.WriteBool(value != null); if (value != null) w.WriteString(value); return w; }
    public static NetWriter Arg<T>(this NetWriter w, T[] value) where T : unmanaged
    {
        w.WriteInt(value?.Length ?? -1);
        if (value != null) foreach (var v in value) w.WriteUnmanaged(v);
        return w;
    }
    public static NetWriter Arg<T>(this NetWriter w, T value, Serializable _ = default) where T : INetworkSerializable
    {
        value.NetworkSerialize(new BufferSerializer<BufferSerializerWriter>(new BufferSerializerWriter(w)));
        return w;
    }

    public static void Arg<T>(this NetReader r, out T value) where T : unmanaged => value = r.ReadUnmanaged<T>();
    public static void Arg(this NetReader r, out string value) => value = r.ReadBool() ? r.ReadString() : null;
    public static void Arg<T>(this NetReader r, out T[] value) where T : unmanaged
    {
        int n = r.ReadInt();
        if (n < 0) { value = null; return; }
        if (n > r.Remaining) throw new InvalidDataException("an array longer than its message");
        value = new T[n];
        for (int i = 0; i < n; i++) value[i] = r.ReadUnmanaged<T>();
    }
    public static void Arg<T>(this NetReader r, out T value, Serializable _ = default) where T : INetworkSerializable, new()
    {
        value = new T();
        value.NetworkSerialize(new BufferSerializer<BufferSerializerReader>(new BufferSerializerReader(r)));
    }
}
