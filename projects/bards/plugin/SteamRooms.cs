#if KETTLE_STEAM
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Kettle;
using Kettle.Net;
using Steamworks;
using Unity.Netcode;
using Unity.Services.Multiplayer;

namespace Bards.Host
{
    /// <summary>
    /// Host/Join over Steam (S2): a room is a public Steam lobby carrying its six-character code; the host's game is
    /// reached through Steam's relay (Steam Networking Sockets, peer to peer by Steam id), so no ports or addresses.
    /// Used when Steam is running and the game is launched with its app id (through Steam, or --steam in development);
    /// otherwise, or when it fails, rooms are LAN codes as before.
    /// </summary>
    public sealed class SteamRooms : IRoomBackend
    {
        const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        bool tried, ready;
        CSteamID lobby = CSteamID.Nil;
        CallResult<LobbyCreated_t> created;
        CallResult<LobbyMatchList_t> listed;

        public string Name => "Steam";

        public bool Available
        {
            get
            {
                if (tried) return ready;
                tried = true;
                try
                {
                    ready = SteamAPI.Init();   // safe to call again after SteamAccount's
                    if (ready) SteamNetworkingUtils.InitRelayNetworkAccess();
                    Log.Info(ready ? "[Steam] rooms through Steam lobbies and the relay" : "[Steam] not available (Steam not running, or no app id): rooms are LAN codes");
                }
                catch (Exception e) { ready = false; Log.Info($"[Steam] not available ({e.GetType().Name}): rooms are LAN codes"); }
                return ready;
            }
        }

        public Task<string> HostAsync(int maxPlayers)
        {
            var tcs = new TaskCompletionSource<string>();
            string code = NewCode();
            created = CallResult<LobbyCreated_t>.Create((r, ioFailure) =>
            {
                if (ioFailure || r.m_eResult != EResult.k_EResultOK) { tcs.TrySetException(new Exception($"lobby not created ({r.m_eResult})")); return; }
                lobby = new CSteamID(r.m_ulSteamIDLobby);
                SteamMatchmaking.SetLobbyData(lobby, "kettle", "1");
                SteamMatchmaking.SetLobbyData(lobby, "code", code);
                SteamMatchmaking.SetLobbyData(lobby, "host", SteamUser.GetSteamID().m_SteamID.ToString());
                NetworkManager.TransportOverride = () => new SteamPeerTransport(CSteamID.Nil);
                tcs.TrySetResult(code);
            });
            created.Set(SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypePublic, Math.Max(2, maxPlayers)));
            return Pumped(tcs.Task);
        }

        public Task<bool> TryJoinAsync(string code)
        {
            var tcs = new TaskCompletionSource<bool>();
            SteamMatchmaking.AddRequestLobbyListStringFilter("code", code, ELobbyComparison.k_ELobbyComparisonEqual);
            SteamMatchmaking.AddRequestLobbyListStringFilter("kettle", "1", ELobbyComparison.k_ELobbyComparisonEqual);
            SteamMatchmaking.AddRequestLobbyListDistanceFilter(ELobbyDistanceFilter.k_ELobbyDistanceFilterWorldwide);
            listed = CallResult<LobbyMatchList_t>.Create((r, ioFailure) =>
            {
                if (ioFailure || r.m_nLobbiesMatching == 0) { tcs.TrySetResult(false); return; }
                var found = SteamMatchmaking.GetLobbyByIndex(0);
                if (!ulong.TryParse(SteamMatchmaking.GetLobbyData(found, "host"), out ulong host)) { tcs.TrySetResult(false); return; }
                var hostId = new CSteamID(host);
                NetworkManager.TransportOverride = () => new SteamPeerTransport(hostId);
                tcs.TrySetResult(true);
            });
            listed.Set(SteamMatchmaking.RequestLobbyList());
            return Pumped(tcs.Task);
        }

        public void Leave()
        {
            if (lobby != CSteamID.Nil) { try { SteamMatchmaking.LeaveLobby(lobby); } catch (Exception) { } lobby = CSteamID.Nil; }
        }

        /// <summary>Waits for Steam's answer, running its callbacks (at most 10 s).</summary>
        static async Task<T> Pumped<T>(Task<T> task)
        {
            var until = DateTime.UtcNow.AddSeconds(10);
            while (!task.IsCompleted)
            {
                SteamAPI.RunCallbacks();
                if (DateTime.UtcNow > until) throw new TimeoutException("Steam didn't answer");
                await Task.Delay(30);
            }
            return await task;
        }

        static string NewCode()
        {
            var chars = new char[6];
            for (int i = 0; i < chars.Length; i++) chars[i] = Alphabet[Random.Shared.Next(Alphabet.Length)];
            return new string(chars);
        }
    }

    /// <summary>The netcode's connection layer over Steam Networking Sockets: the host listens on virtual port 0, a client
    /// connects to the host's Steam id; Steam's relay carries the traffic and authenticates both ends.</summary>
    public sealed class SteamPeerTransport : IPeerTransport
    {
        readonly CSteamID host;
        HSteamListenSocket listen = HSteamListenSocket.Invalid;
        HSteamNetConnection server = HSteamNetConnection.Invalid;
        readonly Dictionary<int, HSteamNetConnection> conns = new Dictionary<int, HSteamNetConnection>();
        readonly Dictionary<uint, int> ids = new Dictionary<uint, int>();
        readonly IntPtr[] messages = new IntPtr[64];
        readonly NetReader reader = new NetReader();
        byte[] buffer = new byte[2048];
        Callback<SteamNetConnectionStatusChangedCallback_t> status;
        int nextId = 1, maxConnections;
        bool running, clientConnected;

        public SteamPeerTransport(CSteamID host) { this.host = host; }

        public bool IsServer { get; private set; }
        public bool IsRunning => running;
        public int LocalPort => 0;
        public event Action<int> Connected;
        public event Action<int, string> Disconnected;
        public event Action<int, NetReader, NetDelivery> Received;
        public event Action<string> Failed;

        public bool StartServer(string listenAddress, int port, int maxConnections, string connectionKey)
        {
            IsServer = true;
            this.maxConnections = maxConnections;
            status = Callback<SteamNetConnectionStatusChangedCallback_t>.Create(OnStatus);
            listen = SteamNetworkingSockets.CreateListenSocketP2P(0, 0, null);
            running = listen != HSteamListenSocket.Invalid;
            if (!running) Failed?.Invoke("Steam listen socket");
            return running;
        }

        public bool StartClient(string address, int port, string connectionKey)
        {
            IsServer = false;
            status = Callback<SteamNetConnectionStatusChangedCallback_t>.Create(OnStatus);
            var id = new SteamNetworkingIdentity();
            id.SetSteamID(host);
            server = SteamNetworkingSockets.ConnectP2P(ref id, 0, 0, null);
            running = server != HSteamNetConnection.Invalid;
            if (!running) Failed?.Invoke("Steam connect");
            return running;
        }

        void OnStatus(SteamNetConnectionStatusChangedCallback_t s)
        {
            var c = s.m_hConn;
            switch (s.m_info.m_eState)
            {
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting:
                    if (IsServer && s.m_info.m_hListenSocket == listen)
                    {
                        if (conns.Count >= maxConnections) { SteamNetworkingSockets.CloseConnection(c, 0, "full", false); break; }
                        SteamNetworkingSockets.AcceptConnection(c);
                    }
                    break;
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected:
                    if (IsServer)
                    {
                        int id = nextId++;
                        conns[id] = c; ids[c.m_HSteamNetConnection] = id;
                        Connected?.Invoke(id);
                    }
                    else if (c == server && !clientConnected) { clientConnected = true; Connected?.Invoke(0); }
                    break;
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer:
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                    string why = s.m_info.m_eState == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer ? "closed by the other side" : "connection problem";
                    SteamNetworkingSockets.CloseConnection(c, 0, null, false);
                    if (IsServer)
                    {
                        if (ids.TryGetValue(c.m_HSteamNetConnection, out int id)) { ids.Remove(c.m_HSteamNetConnection); conns.Remove(id); Disconnected?.Invoke(id, why); }
                    }
                    else if (c == server) { server = HSteamNetConnection.Invalid; running = false; Disconnected?.Invoke(0, why); }
                    break;
            }
        }

        public void Poll()
        {
            if (!running && server == HSteamNetConnection.Invalid && listen == HSteamListenSocket.Invalid) return;
            SteamAPI.RunCallbacks();
            if (IsServer) foreach (var kv in conns) Drain(kv.Key, kv.Value);
            else if (server != HSteamNetConnection.Invalid && clientConnected) Drain(0, server);
        }

        void Drain(int id, HSteamNetConnection c)
        {
            int n;
            while ((n = SteamNetworkingSockets.ReceiveMessagesOnConnection(c, messages, messages.Length)) > 0)
            {
                for (int i = 0; i < n; i++)
                {
                    var m = Marshal.PtrToStructure<SteamNetworkingMessage_t>(messages[i]);
                    if (m.m_cbSize > buffer.Length) buffer = new byte[Math.Max(m.m_cbSize, buffer.Length * 2)];
                    Marshal.Copy(m.m_pData, buffer, 0, m.m_cbSize);
                    SteamNetworkingMessage_t.Release(messages[i]);
                    reader.SetSource(buffer, 0, m.m_cbSize);
                    Received?.Invoke(id, reader, NetDelivery.Reliable);
                }
                if (n < messages.Length) break;
            }
        }

        public unsafe void Send(int connectionId, ReadOnlySpan<byte> data, NetDelivery delivery)
        {
            HSteamNetConnection c = IsServer ? (conns.TryGetValue(connectionId, out var x) ? x : HSteamNetConnection.Invalid) : server;
            if (c == HSteamNetConnection.Invalid) return;
            int flags = delivery == NetDelivery.Reliable ? Constants.k_nSteamNetworkingSend_Reliable : Constants.k_nSteamNetworkingSend_Unreliable;
            fixed (byte* p = data) SteamNetworkingSockets.SendMessageToConnection(c, (IntPtr)p, (uint)data.Length, flags, out _);
        }

        public int MaxUnreliableSize(int connectionId) => 1100;

        public double RoundTripSeconds(int connectionId)
        {
            HSteamNetConnection c = IsServer ? (conns.TryGetValue(connectionId, out var x) ? x : HSteamNetConnection.Invalid) : server;
            if (c == HSteamNetConnection.Invalid) return 0;
            var st = new SteamNetConnectionRealTimeStatus_t();
            var lane = new SteamNetConnectionRealTimeLaneStatus_t();
            return SteamNetworkingSockets.GetConnectionRealTimeStatus(c, ref st, 0, ref lane) == EResult.k_EResultOK ? st.m_nPing / 1000.0 : 0;
        }

        public void Disconnect(int connectionId)
        {
            if (IsServer)
            {
                if (conns.TryGetValue(connectionId, out var c)) { SteamNetworkingSockets.CloseConnection(c, 0, "kicked", true); conns.Remove(connectionId); ids.Remove(c.m_HSteamNetConnection); }
            }
            else if (server != HSteamNetConnection.Invalid) { SteamNetworkingSockets.CloseConnection(server, 0, "left", true); server = HSteamNetConnection.Invalid; }
        }

        public void Shutdown()
        {
            foreach (var c in conns.Values) SteamNetworkingSockets.CloseConnection(c, 0, "shutdown", true);
            conns.Clear(); ids.Clear();
            if (server != HSteamNetConnection.Invalid) SteamNetworkingSockets.CloseConnection(server, 0, "shutdown", true);
            if (listen != HSteamListenSocket.Invalid) SteamNetworkingSockets.CloseListenSocket(listen);
            server = HSteamNetConnection.Invalid; listen = HSteamListenSocket.Invalid;
            status?.Dispose(); status = null;
            running = false;
        }
    }
}
#endif
