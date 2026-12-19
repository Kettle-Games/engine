

namespace Kettle.Net
{
    /// <summary>
    /// What the netcode needs from a connection layer: one server with numbered connections, or one client connected to
    /// it (connection 0), reliable and unreliable messages, events raised from <see cref="Poll"/> on the main thread.
    /// <see cref="UdpTransport"/> (LiteNetLib, LAN and direct) is the engine's; a game can bring others (Steam's relay).
    /// </summary>
    public interface IPeerTransport
    {
        bool IsServer { get; }
        bool IsRunning { get; }
        /// <summary>The UDP port listened on (0 when there is none, as over a relay).</summary>
        int LocalPort { get; }
        /// <summary>connectionId</summary>
        event Action<int> Connected;
        /// <summary>connectionId, reason</summary>
        event Action<int, string> Disconnected;
        /// <summary>connectionId, payload (valid only during the call), delivery</summary>
        event Action<int, NetReader, NetDelivery> Received;
        /// <summary>Low-level failure.</summary>
        event Action<string> Failed;
        bool StartServer(string listenAddress, int port, int maxConnections, string connectionKey);
        bool StartClient(string address, int port, string connectionKey);
        void Poll();
        void Send(int connectionId, byte[] data, int length, NetDelivery delivery);
        /// <summary>Largest payload an unreliable message can carry for this connection.</summary>
        int MaxUnreliableSize(int connectionId);
        /// <summary>Round-trip time in seconds (0 when unknown).</summary>
        double RoundTripSeconds(int connectionId);
        void Disconnect(int connectionId);
        void Shutdown();
    }

    /// <summary>A transport whose rooms have codes of their own (Steam's lobbies); LAN rooms' codes come from the
    /// host's address (<see cref="RoomCode"/>).</summary>
    public interface IRoomCodes
    {
        /// <summary>The room's code (null until known).</summary>
        string RoomCode { get; }
    }
}
