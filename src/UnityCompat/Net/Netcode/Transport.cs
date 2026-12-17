using System;
using Kettle.Net;
using UnityEngine;

namespace Unity.Netcode
{
    public enum NetworkDelivery { Unreliable, UnreliableSequenced, Reliable, ReliableSequenced, ReliableFragmentedSequenced }
    public enum NetworkEvent { Data, Connect, Disconnect, TransportFailure, Nothing }

    /// <summary>Base of the transport component on the NetworkManager object. Kettle's transports run over <see cref="UdpTransport"/> (LiteNetLib).</summary>
    public abstract class NetworkTransport : MonoBehaviour
    {
        public virtual ulong ServerClientId => 0;
        public virtual bool IsSupported => true;

        /// <summary>Address/port the server listens on and the client connects to.</summary>
        internal abstract string ListenAddress { get; }
        internal abstract string ConnectAddress { get; }
        internal abstract ushort Port { get; }
        internal virtual int DisconnectTimeoutMs => 10000;
        internal virtual int ConnectAttempts => 20;
    }
}

namespace Unity.Netcode.Transports.UTP
{
    /// <summary>
    /// NGO's UnityTransport, mapped onto LiteNetLib UDP. The serialized fields keep their Unity names so the scene
    /// YAML fills them; relay / websockets / encryption are not supported (logged once if set).
    /// </summary>
    public class UnityTransport : NetworkTransport
    {
        public enum ProtocolType { UnityTransport, RelayUnityTransport }

        [Serializable]
        public struct ConnectionAddressData
        {
            public string Address;
            public ushort Port;
            public string ServerListenAddress;
            public System.Net.IPEndPoint ServerEndPoint => new System.Net.IPEndPoint(System.Net.IPAddress.Parse(Address), Port);
            public System.Net.IPEndPoint ListenEndPoint => new System.Net.IPEndPoint(System.Net.IPAddress.Parse(string.IsNullOrEmpty(ServerListenAddress) ? "0.0.0.0" : ServerListenAddress), Port);
        }

        [Serializable]
        public struct SimulatorParameters
        {
            public int PacketDelayMS;
            public int PacketJitterMS;
            public int PacketDropRate;
        }

        public const int InitialMaxPacketQueueSize = 128;
        public const int InitialMaxPayloadSize = 6144;

        [SerializeField] ProtocolType m_ProtocolType;
        [SerializeField] bool m_UseWebSockets;
        [SerializeField] bool m_UseEncryption;
        [SerializeField] int m_MaxPacketQueueSize = InitialMaxPacketQueueSize;
        [SerializeField] int m_MaxPayloadSize = InitialMaxPayloadSize;
        [SerializeField] int m_HeartbeatTimeoutMS = 500;
        [SerializeField] int m_ConnectTimeoutMS = 1000;
        [SerializeField] int m_MaxConnectAttempts = 60;
        [SerializeField] int m_DisconnectTimeoutMS = 30000;
        public ConnectionAddressData ConnectionData = new ConnectionAddressData { Address = "127.0.0.1", Port = 7777, ServerListenAddress = "127.0.0.1" };
        public SimulatorParameters DebugSimulator;

        public ProtocolType Protocol => m_ProtocolType;
        public bool UseWebSockets { get => m_UseWebSockets; set => m_UseWebSockets = value; }
        public bool UseEncryption { get => m_UseEncryption; set => m_UseEncryption = value; }
        public int MaxPacketQueueSize { get => m_MaxPacketQueueSize; set => m_MaxPacketQueueSize = value; }
        public int MaxPayloadSize { get => m_MaxPayloadSize; set => m_MaxPayloadSize = value; }
        public int HeartbeatTimeoutMS { get => m_HeartbeatTimeoutMS; set => m_HeartbeatTimeoutMS = value; }
        public int ConnectTimeoutMS { get => m_ConnectTimeoutMS; set => m_ConnectTimeoutMS = value; }
        public int MaxConnectAttempts { get => m_MaxConnectAttempts; set => m_MaxConnectAttempts = value; }
        public int DisconnectTimeoutMS { get => m_DisconnectTimeoutMS; set => m_DisconnectTimeoutMS = value; }

        internal override string ListenAddress => string.IsNullOrEmpty(ConnectionData.ServerListenAddress) ? "0.0.0.0" : ConnectionData.ServerListenAddress;
        internal override string ConnectAddress => string.IsNullOrEmpty(ConnectionData.Address) ? "127.0.0.1" : ConnectionData.Address;
        internal override ushort Port => ConnectionData.Port == 0 ? (ushort)RoomCode.DefaultPort : ConnectionData.Port;
        // NGO's 30 s disconnect timeout is long for a game that is meant to notice a dropped player; keep it but cap at 15 s.
        internal override int DisconnectTimeoutMs => Math.Clamp(m_DisconnectTimeoutMS, 2000, 15000);
        internal override int ConnectAttempts => Math.Clamp(m_MaxConnectAttempts, 5, 60);

        public void SetConnectionData(string ipv4Address, ushort port, string listenAddress = null)
        {
            ConnectionData = new ConnectionAddressData { Address = ipv4Address, Port = port, ServerListenAddress = listenAddress ?? ipv4Address };
        }
        public void SetConnectionData(System.Net.IPEndPoint endPoint, System.Net.IPEndPoint listenEndPoint = default)
        {
            SetConnectionData(endPoint.Address.ToString(), (ushort)endPoint.Port, listenEndPoint?.Address.ToString());
        }
        public void SetRelayServerData(object serverData) => Kettle.Log.NotYet("UnityTransport.SetRelayServerData (no Unity Relay; use a room code)");
        public void SetHostRelayData(string ipAddress, ushort port, byte[] allocationIdBytes, byte[] keyBytes, byte[] connectionDataBytes, bool isSecure = false) => Kettle.Log.NotYet("UnityTransport.SetHostRelayData");
        public void SetClientRelayData(string ipAddress, ushort port, byte[] allocationIdBytes, byte[] keyBytes, byte[] connectionDataBytes, byte[] hostConnectionDataBytes, bool isSecure = false) => Kettle.Log.NotYet("UnityTransport.SetClientRelayData");
        public void SetDebugSimulatorParameters(int packetDelay, int packetJitter, int dropRate) { DebugSimulator = new SimulatorParameters { PacketDelayMS = packetDelay, PacketJitterMS = packetJitter, PacketDropRate = dropRate }; }
    }
}
