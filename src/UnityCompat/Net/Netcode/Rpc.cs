using System;
using System.Collections.Generic;

namespace Unity.Netcode
{
    public enum SendTo { Owner, NotOwner, Server, NotServer, Me, NotMe, Everyone, ClientsAndHost, Authority, NotAuthority, SpecifiedInParams }
    public enum RpcDelivery { Reliable = 0, Unreliable }
    public enum RpcInvokePermission { Everyone, Owner, Server }

    /// <summary>
    /// Marks a NetworkBehaviour method as a remote procedure call. Kettle's RPC source generator
    /// (src/Kettle.Net/Generators) intercepts every call to such a method: it serializes the arguments and sends
    /// them to the targets, and runs the body locally only when this machine is one of them.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public class RpcAttribute : Attribute
    {
        public RpcDelivery Delivery = RpcDelivery.Reliable;
        public bool RequireOwnership;
        public bool DeferLocal;
        public bool AllowTargetOverride;
        public RpcInvokePermission InvokePermission;
        public SendTo Target { get; }
        public RpcAttribute(SendTo target) { Target = target; }
        protected RpcAttribute() { }

        public struct RpcAttributeParams
        {
            public RpcDelivery Delivery;
            public bool RequireOwnership;
            public bool DeferLocal;
            public bool AllowTargetOverride;
        }
    }

    [AttributeUsage(AttributeTargets.Method)]
    public class ServerRpcAttribute : RpcAttribute
    {
        public new bool RequireOwnership = true;
        public ServerRpcAttribute() : base(SendTo.Server) { }
    }

    [AttributeUsage(AttributeTargets.Method)]
    public class ClientRpcAttribute : RpcAttribute
    {
        public ClientRpcAttribute() : base(SendTo.ClientsAndHost) { }
    }

    public struct RpcSendParams
    {
        public BaseRpcTarget Target;
        public LocalDeferMode LocalDeferMode;
    }
    public enum LocalDeferMode { Default, Defer, SendImmediate }

    public struct RpcReceiveParams
    {
        public ulong SenderClientId;
    }

    public struct RpcParams
    {
        public RpcSendParams Send;
        public RpcReceiveParams Receive;
        public static implicit operator RpcParams(RpcSendParams send) => new RpcParams { Send = send };
        public static implicit operator RpcParams(BaseRpcTarget target) => new RpcParams { Send = new RpcSendParams { Target = target } };
        public static implicit operator RpcParams(RpcReceiveParams receive) => new RpcParams { Receive = receive };
    }

    public abstract class BaseRpcTarget
    {
        internal readonly SendTo Kind;
        internal readonly ulong[] Ids;
        internal BaseRpcTarget(SendTo kind, ulong[] ids) { Kind = kind; Ids = ids; }
    }

    /// <summary>Targets for SendTo.SpecifiedInParams (Kettle: the fixed kinds; per-client lists are not yet supported).</summary>
    public class RpcTarget
    {
        sealed class Fixed : BaseRpcTarget { public Fixed(SendTo k) : base(k, null) { } }
        public static readonly BaseRpcTarget Everyone = new Fixed(SendTo.Everyone);
        public static readonly BaseRpcTarget Owner = new Fixed(SendTo.Owner);
        public static readonly BaseRpcTarget NotOwner = new Fixed(SendTo.NotOwner);
        public static readonly BaseRpcTarget Server = new Fixed(SendTo.Server);
        public static readonly BaseRpcTarget NotServer = new Fixed(SendTo.NotServer);
        public static readonly BaseRpcTarget Me = new Fixed(SendTo.Me);
        public static readonly BaseRpcTarget NotMe = new Fixed(SendTo.NotMe);
        public static readonly BaseRpcTarget ClientsAndHost = new Fixed(SendTo.ClientsAndHost);
        public static readonly BaseRpcTarget Authority = new Fixed(SendTo.Authority);
        public static readonly BaseRpcTarget NotAuthority = new Fixed(SendTo.NotAuthority);
    }

    // Legacy RPC parameter types (ServerRpc / ClientRpc). Passed through, not serialized.
    public struct ServerRpcSendParams { }
    public struct ServerRpcReceiveParams { public ulong SenderClientId; }
    public struct ServerRpcParams { public ServerRpcSendParams Send; public ServerRpcReceiveParams Receive; }
    public struct ClientRpcSendParams { public IReadOnlyList<ulong> TargetClientIds; }
    public struct ClientRpcReceiveParams { }
    public struct ClientRpcParams { public ClientRpcSendParams Send; public ClientRpcReceiveParams Receive; }
}
