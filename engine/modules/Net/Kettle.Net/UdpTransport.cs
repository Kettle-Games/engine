

using System.Net;
using System.Net.Sockets;
using LiteNetLib;

namespace Kettle.Net
{
    public enum NetDelivery : byte { Reliable, Unreliable }

    /// <summary>
    /// The engine's transport: reliable-ordered and unreliable UDP over LiteNetLib. A server accepts peers;
    /// a client has exactly one peer (the server, connection id 0). Events are raised from <see cref="Poll"/>
    /// on the caller's thread. Connection ids are LiteNetLib peer ids + 1 on the server.
    /// </summary>
    public sealed class UdpTransport : INetEventListener, IPeerTransport
    {
        NetManager manager;
        readonly Dictionary<int, NetPeer> peers = new Dictionary<int, NetPeer>();
        readonly NetReader reader = new NetReader();
        string key;
        int maxConnections;
        NetPeer serverPeer;

        public bool IsServer { get; private set; }
        public bool IsRunning => manager != null && manager.IsRunning;
        public int LocalPort => manager?.LocalPort ?? 0;

        /// <summary>connectionId</summary>
        public event Action<int> Connected;
        /// <summary>connectionId, reason</summary>
        public event Action<int, string> Disconnected;
        /// <summary>connectionId, payload (valid only during the call), delivery</summary>
        public event Action<int, NetReader, NetDelivery> Received;
        /// <summary>Low-level failure (socket error).</summary>
        public event Action<string> Failed;

        public int DisconnectTimeoutMs = 10000;
        public int MaxConnectAttempts = 20;

        public bool StartServer(string listenAddress, int port, int maxConnections, string connectionKey)
        {
            Shutdown();
            IsServer = true;
            key = connectionKey;
            this.maxConnections = maxConnections;
            manager = CreateManager();
            var v4 = string.IsNullOrEmpty(listenAddress) || listenAddress == "0.0.0.0" ? IPAddress.Any : IPAddress.TryParse(listenAddress, out var given) ? given : null;
            if (v4 == null || port is < 0 or > 65535) { Log.Warn($"net: can't listen on {listenAddress}:{port}: not an address and a port"); manager = null; return false; }
            // Loopback only: no IPv6 socket either (binding IPv6Any is a public listen, which makes Windows ask about the firewall).
            bool loopback = IPAddress.IsLoopback(v4);
            manager.IPv6Enabled = !loopback;
            if (!manager.Start(v4, loopback ? IPAddress.IPv6Loopback : IPAddress.IPv6Any, port)) { Log.Warn($"net: could not listen on {v4}:{port}"); manager = null; return false; }
            Log.Info($"net: listening on {v4}:{manager.LocalPort}{(loopback ? " (loopback only)" : "")}");
            return true;
        }

        public bool StartClient(string address, int port, string connectionKey)
        {
            Shutdown();
            IsServer = false;
            key = connectionKey;
            manager = CreateManager();
            // Connecting to this machine: bind the client socket to loopback too, never to every interface.
            bool loopback = IPAddress.TryParse(address, out var ip) && IPAddress.IsLoopback(ip) && ip.AddressFamily == AddressFamily.InterNetwork;
            manager.IPv6Enabled = !loopback;
            bool started = loopback ? manager.Start(IPAddress.Loopback, IPAddress.IPv6Loopback, 0) : manager.Start();
            if (!started) { manager = null; return false; }
            try { serverPeer = manager.Connect(address, port, connectionKey); }
            catch (Exception e) when (e is SocketException or ArgumentException)   // a name nothing answers to, a port that can't be
            {
                Log.Warn($"net: can't connect to {address}:{port}: {e.Message}");
                Shutdown();
                return false;
            }
            Log.Info($"net: connecting to {address}:{port}");
            return serverPeer != null;
        }

        NetManager CreateManager()
        {
            var m = NewManager();
            FillPacketPool(m, PacketsUpFront);
            return m;
        }

        /// <summary>Packets LiteNetLib's pool starts with (full size, ~1.4 KB each).</summary>
        public static int PacketsUpFront = 256;

        /// <summary>LiteNetLib makes a packet whenever its pool is empty, on the sending thread (ours), and the pool only
        /// grows as packets come back: so it allocates at each new peak of packets in flight for seconds after starting
        /// (longer on a slow machine). Filling it up front, through its own get and recycle (internal: there's no public
        /// way), makes playing allocate nothing from the start. If that ever fails (a new LiteNetLib), it just warms as before.</summary>
        [System.Diagnostics.CodeAnalysis.DynamicDependency(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicMethods, "LiteNetLib.LiteNetManager", "LiteNetLib")]
        [System.Diagnostics.CodeAnalysis.DynamicDependency(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicConstructors, "LiteNetLib.NetEvent", "LiteNetLib")]
        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "kept by DynamicDependency")]
        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "kept by DynamicDependency")]
        static void FillPacketPool(NetManager m, int count)
        {
            try
            {
                var type = typeof(NetManager).BaseType;
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var get = type?.GetMethod("PoolGetPacket", flags);
                var put = type?.GetMethod("PoolRecycle", flags);
                if (get == null || put == null) { Log.Warn("net: LiteNetLib's packet pool can't be filled up front (no PoolGetPacket/PoolRecycle)"); return; }
                var held = new object[count];
                var size = new object[] { NetConstants.MaxPacketSize };
                for (int i = 0; i < count; i++) held[i] = get.Invoke(m, size);
                for (int i = 0; i < count; i++) put.Invoke(m, [held[i]]);
                // and its events (made on its receive thread when its pool is empty, given back after our poll)
                var eventType = type.Assembly.GetType("LiteNetLib.NetEvent");
                var make = eventType?.GetConstructor(flags | System.Reflection.BindingFlags.Public, [type]);
                var recycle = type.GetMethod("RecycleEvent", flags);
                if (make == null || recycle == null) { Log.Warn("net: LiteNetLib's event pool can't be filled up front (no NetEvent/RecycleEvent)"); return; }
                for (int i = 0; i < count; i++) recycle.Invoke(m, [make.Invoke([m])]);
            }
            catch (Exception e) { Log.Warn("net: couldn't fill LiteNetLib's packet pool up front: " + e.Message); }
        }

        NetManager NewManager() => new NetManager(this)
        {
            AutoRecycle = true,
            DisconnectTimeout = DisconnectTimeoutMs,
            MaxConnectAttempts = MaxConnectAttempts,
            UnsyncedEvents = false,
            ChannelsCount = 1,
            UpdateTime = 5,
            EnableStatistics = true,
        };

        /// <summary>What the game handed to send (payload), and packets and bytes as LiteNetLib put them on the wire
        /// (its headers, acks and pings included; not UDP/IP's 28 bytes a packet). Since the transport started.</summary>
        public long PayloadBytesSent { get; private set; }
        public long WireBytesSent => manager?.Statistics.BytesSent ?? 0;
        public long WirePacketsSent => manager?.Statistics.PacketsSent ?? 0;
        public long WireBytesReceived => manager?.Statistics.BytesReceived ?? 0;

        public void Poll() => manager?.PollEvents();

        public void Send(int connectionId, byte[] data, int length, NetDelivery delivery)
        {
            NetPeer p = IsServer ? (peers.TryGetValue(connectionId, out var x) ? x : null) : serverPeer;
            if (p == null || p.ConnectionState != ConnectionState.Connected) return;
            PayloadBytesSent += length;
            p.Send(data, 0, length, delivery == NetDelivery.Reliable ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Unreliable);
        }

        /// <summary>Largest payload an unreliable packet can carry for this connection.</summary>
        public int MaxUnreliableSize(int connectionId)
        {
            NetPeer p = IsServer ? (peers.TryGetValue(connectionId, out var x) ? x : null) : serverPeer;
            return p != null ? p.GetMaxSinglePacketSize(DeliveryMethod.Unreliable) : 1000;
        }

        /// <summary>Round-trip time in seconds (0 when unknown).</summary>
        public double RoundTripSeconds(int connectionId)
        {
            NetPeer p = IsServer ? (peers.TryGetValue(connectionId, out var x) ? x : null) : serverPeer;
            return p != null ? p.RoundTripTime / 1000.0 : 0;
        }

        public void Disconnect(int connectionId)
        {
            if (IsServer) { if (peers.TryGetValue(connectionId, out var p)) manager.DisconnectPeer(p); }
            else if (serverPeer != null) manager.DisconnectPeer(serverPeer);
        }

        public void Shutdown()
        {
            if (manager == null) return;
            try { manager.DisconnectAll(); manager.Stop(true); } catch (Exception e) { Log.Warn("net: stop: " + e.Message); }
            manager = null;
            peers.Clear();
            serverPeer = null;
        }

        // An exception out of one of these would lose the rest of the poll's events with it (messages, other players).
        static void Tell<T>(Action<T> to, T a) { try { to?.Invoke(a); } catch (Exception e) { Log.Error("net: connected: " + e); } }
        static void Tell<T, U>(Action<T, U> to, T a, U b) { try { to?.Invoke(a, b); } catch (Exception e) { Log.Error("net: disconnected: " + e); } }

        // ---- LiteNetLib events ----
        void INetEventListener.OnConnectionRequest(ConnectionRequest request)
        {
            if (!IsServer || peers.Count >= maxConnections) { request.Reject(); return; }
            request.AcceptIfKey(key);
        }

        /// <summary>Unreliable packets a peer can hold between LiteNetLib's sends without growing.</summary>
        public static int UnreliableUpFront = 256;

        /// <summary>LiteNetLib queues a peer's unreliable packets in two arrays (swapped as it sends) that start at 8 and
        /// double, on the sending thread (ours), whenever more wait than they hold. A slow machine, or a simulated network
        /// letting a backlog go at once, gets there: 152 bytes for 16, then more. Made big up front, under LiteNetLib's own
        /// lock, through its internal fields (no public way). If that ever fails (a new LiteNetLib), they grow as before.</summary>
        [System.Diagnostics.CodeAnalysis.DynamicDependency(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicFields, "LiteNetLib.LiteNetPeer", "LiteNetLib")]
        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "kept by DynamicDependency")]
        static void GrowUnreliableQueue(NetPeer peer, int size)
        {
            try
            {
                var type = typeof(NetPeer).BaseType;
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var gate = type?.GetField("_unreliableChannelLock", flags)?.GetValue(peer);
                var first = type?.GetField("_unreliableChannel", flags);
                var second = type?.GetField("_unreliableSecondQueue", flags);
                if (gate == null || first == null || second == null) { Log.Warn("net: LiteNetLib's unreliable queue can't be made big up front (no _unreliableChannel)"); return; }
                lock (gate)
                    foreach (var f in new[] { first, second })
                        if (f.GetValue(peer) is Array a && a.Length < size)
                        {
                            var bigger = Array.CreateInstanceFromArrayType(a.GetType(), size);
                            Array.Copy(a, bigger, a.Length);
                            f.SetValue(peer, bigger);
                        }
            }
            catch (Exception e) { Log.Warn("net: couldn't make LiteNetLib's unreliable queue big up front: " + e.Message); }
        }

        void INetEventListener.OnPeerConnected(NetPeer peer)
        {
            GrowUnreliableQueue(peer, UnreliableUpFront);
            if (IsServer) { peers[peer.Id + 1] = peer; Tell(Connected, peer.Id + 1); }
            else { serverPeer = peer; Tell(Connected, 0); }
        }

        void INetEventListener.OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
        {
            if (IsServer)
            {
                if (peers.Remove(peer.Id + 1)) Tell(Disconnected, peer.Id + 1, info.Reason.ToString());
            }
            else
            {
                serverPeer = null;
                Tell(Disconnected, 0, info.Reason.ToString());
            }
        }

        void INetEventListener.OnNetworkError(IPEndPoint endPoint, SocketError socketError)
        {
            Log.Warn($"net: socket error {socketError} ({endPoint})");
            Failed?.Invoke(socketError.ToString());
        }

        void INetEventListener.OnNetworkReceive(NetPeer peer, NetPacketReader packet, byte channel, DeliveryMethod method)
        {
            reader.SetSource(packet.RawData, packet.Position, packet.AvailableBytes);
            try { Received?.Invoke(IsServer ? peer.Id + 1 : 0, reader, method == DeliveryMethod.Unreliable ? NetDelivery.Unreliable : NetDelivery.Reliable); }
            catch (Exception e) { Log.Error("net: receive: " + e); }
        }

        void INetEventListener.OnNetworkReceiveUnconnected(IPEndPoint remoteEndPoint, NetPacketReader reader, UnconnectedMessageType messageType) { }
        void INetEventListener.OnNetworkLatencyUpdate(NetPeer peer, int latency) { }
    }
}
