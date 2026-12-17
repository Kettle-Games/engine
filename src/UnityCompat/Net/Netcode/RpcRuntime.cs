using System;
using System.Collections.Generic;
using Kettle.Net;
using Unity.Netcode;

namespace Kettle.Compat.Net
{
    /// <summary>
    /// What the RPC source generator's code calls. For each [Rpc] method the generator registers an invoker
    /// (at module load) and intercepts every call site:
    /// <code>
    /// var s = RpcRuntime.Begin(this, id);
    /// if (s.Send) { RpcRuntime.Write(ref s, arg0); ...; RpcRuntime.End(this, ref s); }
    /// if (s.InvokeLocal) &lt;original body&gt;(args);
    /// </code>
    /// Ids are FNV-1a hashes of "Type.Method(param types)", so they match between builds of the same code.
    /// </summary>
    public static class RpcRuntime
    {
        public delegate void Invoker(NetworkBehaviour target, FastBufferReader reader, RpcParams rpcParams);

        internal sealed class Info
        {
            public uint Id;
            public Type DeclaringType;
            public string Name;
            public SendTo SendTo;
            public RpcDelivery Delivery;
            public bool RequireOwnership;
            public Invoker Invoke;
        }

        static readonly Dictionary<uint, Info> byId = new Dictionary<uint, Info>();
        internal static int Count => byId.Count;
        internal static bool TryGet(uint id, out Info info) => byId.TryGetValue(id, out info);

        public static void Register(Type declaringType, uint rpcId, string name, SendTo sendTo, RpcDelivery delivery, bool requireOwnership, Invoker invoker)
        {
            byId[rpcId] = new Info { Id = rpcId, DeclaringType = declaringType, Name = name, SendTo = sendTo, Delivery = delivery, RequireOwnership = requireOwnership, Invoke = invoker };
        }

        public struct SendState
        {
            public bool Send;
            public bool InvokeLocal;
            internal NetWriter Writer;
            internal Info Info;
        }

        public static SendState Begin(NetworkBehaviour self, uint rpcId)
        {
            var s = default(SendState);
            if (!byId.TryGetValue(rpcId, out var info)) return s;
            var m = self.NetworkManager;
            // NGO: with no session running an RPC does nothing at all (not even locally).
            if (m == null || !m.IsListening || m.ShutdownInProgress) return s;
            if (!self.IsSpawned)
            {
                Log.Error($"[Netcode] {info.Name} called on '{self.name}', which is not spawned.");
                return s;
            }
            if (info.RequireOwnership && !self.IsOwner)
            {
                Log.Error($"[Netcode] Only the owner can invoke {info.Name} (RequireOwnership).");
                return s;
            }
            s.Info = info;
            m.RpcRoute(self, info, out s.InvokeLocal, out s.Send);
            if (s.Send) s.Writer = m.BeginRpcMessage(self, info);
            return s;
        }

        public static void Write<T>(ref SendState s, T value) => NetSerializer<T>.Write(s.Writer, value);

        public static void End(NetworkBehaviour self, ref SendState s)
        {
            if (s.Writer == null) return;
            try { self.NetworkManager.EndRpcMessage(self, s.Info, s.Writer); }
            finally { NetWriter.Return(s.Writer); s.Writer = null; }
        }

        public static T Read<T>(FastBufferReader reader) => NetSerializer<T>.Read(reader.R);

        /// <summary>The id the generator assigns (FNV-1a 32 of the signature string).</summary>
        public static uint Hash(string signature)
        {
            uint h = 2166136261;
            foreach (char c in signature) { h ^= c; h *= 16777619; }
            return h;
        }
    }
}
