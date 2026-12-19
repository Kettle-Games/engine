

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
            var v4 = string.IsNullOrEmpty(listenAddress) || listenAddress == "0.0.0.0" ? IPAddress.Any : IPAddress.Parse(listenAddress);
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
            serverPeer = manager.Connect(address, port, connectionKey);
            Log.Info($"net: connecting to {address}:{port}");
            return serverPeer != null;
        }

        NetManager CreateManager() => new NetManager(this)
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

        // ---- LiteNetLib events ----
        void INetEventListener.OnConnectionRequest(ConnectionRequest request)
        {
            if (!IsServer || peers.Count >= maxConnections) { request.Reject(); return; }
            request.AcceptIfKey(key);
        }

        void INetEventListener.OnPeerConnected(NetPeer peer)
        {
            if (IsServer) { peers[peer.Id + 1] = peer; Connected?.Invoke(peer.Id + 1); }
            else { serverPeer = peer; Connected?.Invoke(0); }
        }

        void INetEventListener.OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
        {
            if (IsServer)
            {
                if (peers.Remove(peer.Id + 1)) Disconnected?.Invoke(peer.Id + 1, info.Reason.ToString());
            }
            else
            {
                serverPeer = null;
                Disconnected?.Invoke(0, info.Reason.ToString());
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
            catch (Exception e) { Log.Warn("net: receive: " + e); }
        }

        void INetEventListener.OnNetworkReceiveUnconnected(IPEndPoint remoteEndPoint, NetPacketReader reader, UnconnectedMessageType messageType) { }
        void INetEventListener.OnNetworkLatencyUpdate(NetPeer peer, int latency) { }
    }
}
