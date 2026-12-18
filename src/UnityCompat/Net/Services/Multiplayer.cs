using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Kettle.Net;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;

namespace Unity.Services.Multiplayer
{
    public enum SessionError { None, Unknown, NotAuthorized, InvalidParameter, NotFound, Forbidden, AllocationAlreadyExists, NetworkManagerNotInitialized, TransportInvalid, NetworkSetupFailed, SessionNotFound, InvalidJoinCode }

    public class SessionException : Exception
    {
        public SessionError Error { get; }
        public SessionException(string message, SessionError error) : base(message) { Error = error; }
    }

    public abstract class BaseSessionOptions
    {
        public string Name { get; set; }
        public int MaxPlayers { get; set; } = 8;
        public bool IsPrivate { get; set; }
        public bool IsLocked { get; set; }
        public string Password { get; set; }
        public Dictionary<string, object> SessionProperties { get; set; } = new Dictionary<string, object>();
        public Dictionary<string, object> PlayerProperties { get; set; } = new Dictionary<string, object>();
        internal bool Relay;
    }
    public class SessionOptions : BaseSessionOptions { }
    public class JoinSessionOptions { public string Password { get; set; } public Dictionary<string, object> PlayerProperties { get; set; } }

    public static class SessionOptionsExtensions
    {
        /// <summary>Unity Relay isn't available; Kettle hosts directly and the join code carries the host's address.</summary>
        public static T WithRelayNetwork<T>(this T options, string region = null) where T : BaseSessionOptions { options.Relay = true; return options; }
        public static T WithDirectNetwork<T>(this T options, string listenIp = "0.0.0.0", string publishIp = null, int port = 0) where T : BaseSessionOptions => options;
        public static T WithDistributedAuthorityNetwork<T>(this T options, string region = null) where T : BaseSessionOptions => options;
    }

    public interface IReadOnlyPlayer { string Id { get; } }

    public interface ISession
    {
        string Id { get; }
        string Code { get; }
        string Name { get; }
        bool IsHost { get; }
        int MaxPlayers { get; }
        int PlayerCount { get; }
        int AvailableSlots { get; }
        bool IsPrivate { get; }
        bool IsLocked { get; }
        event Action Changed;
        event Action Deleted;
        event Action RemovedFromSession;
        event Action<string> PlayerJoined;
        event Action<string> PlayerHasLeft;
        Task LeaveAsync();
        Task RefreshAsync();
    }

    public interface IHostSession : ISession { Task DeleteAsync(); Task SavePropertiesAsync(); }

    sealed class DirectSession : IHostSession
    {
        public string Id { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public bool IsHost { get; set; }
        public int MaxPlayers { get; set; }
        public int PlayerCount { get { var m = NetworkManager.Singleton; return m != null && m.IsListening ? Math.Max(1, m.ConnectedClientsIds.Count) : 0; } }
        public int AvailableSlots => Math.Max(0, MaxPlayers - PlayerCount);
        public bool IsPrivate => true;
        public bool IsLocked => false;
#pragma warning disable CS0067
        public event Action Changed;
        public event Action Deleted;
        public event Action RemovedFromSession;
        public event Action<string> PlayerJoined;
        public event Action<string> PlayerHasLeft;
#pragma warning restore CS0067

        public Task LeaveAsync()
        {
            var m = NetworkManager.Singleton;
            if (m != null && m.IsListening) m.Shutdown();
            return Task.CompletedTask;
        }
        public Task RefreshAsync() => Task.CompletedTask;
        public Task DeleteAsync() => LeaveAsync();
        public Task SavePropertiesAsync() => Task.CompletedTask;
    }

    /// <summary>
    /// Kettle: rooms found by code through a service (Steam lobbies over Steam's relay), behind the same room codes as
    /// LAN play. HostAsync opens a room and returns its code; TryJoinAsync finds one (false: no such room). Either sets
    /// <see cref="NetworkManager.TransportOverride"/> for the start that follows. Without a backend, or when it isn't
    /// available or fails, rooms are LAN codes.
    /// </summary>
    public interface IRoomBackend
    {
        string Name { get; }
        bool Available { get; }
        Task<string> HostAsync(int maxPlayers);
        Task<bool> TryJoinAsync(string code);
        void Leave();
    }

    public interface IMultiplayerService
    {
        Task<IHostSession> CreateSessionAsync(SessionOptions sessionOptions);
        Task<ISession> JoinSessionByCodeAsync(string sessionCode, JoinSessionOptions sessionOptions = null);
        Task<ISession> JoinSessionByIdAsync(string sessionId, JoinSessionOptions sessionOptions = null);
        Task<ISession> CreateOrJoinSessionAsync(string sessionId, SessionOptions sessionOptions);
        IReadOnlyDictionary<string, ISession> Sessions { get; }
    }

    /// <summary>
    /// Sessions without Unity's backend: CreateSessionAsync starts an NGO host on this machine (UDP port 7777, or the
    /// next free one) and its Code is a room code of the LAN address; JoinSessionByCodeAsync decodes it (a plain
    /// "ip[:port]" works too) and connects as a client, completing once the host has synchronized us.
    /// </summary>
    public sealed class MultiplayerService : IMultiplayerService
    {
        public static IMultiplayerService Instance { get; } = new MultiplayerService();

        /// <summary>Kettle: where Create Room listens ("0.0.0.0" = every interface, for LAN play) and its first port
        /// (0 = the transport's, else 7777). The engine's --net-host sets 127.0.0.1 and a port for local tests.</summary>
        internal static string HostListenAddress = "0.0.0.0";
        internal static ushort HostPort;
        readonly Dictionary<string, ISession> sessions = new Dictionary<string, ISession>();
        public IReadOnlyDictionary<string, ISession> Sessions => sessions;

        /// <summary>Kettle: rooms through a service (set by a game's plug-in, e.g. Steam), LAN codes when null.</summary>
        public static IRoomBackend Rooms;

        public async Task<IHostSession> CreateSessionAsync(SessionOptions options)
        {
            options ??= new SessionOptions();
            var backend = Rooms;
            if (backend != null && backend.Available)
            {
                var m0 = RequireManager();
                string code = null;
                try { code = await backend.HostAsync(options.MaxPlayers); }
                catch (Exception e) { Kettle.Log.Warn($"[Services] {backend.Name} couldn't open a room ({e.Message}); hosting on the LAN"); }
                if (code != null)
                {
                    m0.MaxRemoteClients = Math.Max(1, options.MaxPlayers - 1);
                    if (m0.StartHost())
                    {
                        var s = new DirectSession { Id = Guid.NewGuid().ToString("N"), Code = code, Name = options.Name ?? "Room", IsHost = true, MaxPlayers = options.MaxPlayers };
                        sessions[s.Id] = s;
                        Kettle.Log.Info($"[Services] Hosting room {code} through {backend.Name}.");
                        return s;
                    }
                    NetworkManager.TransportOverride = null;
                    backend.Leave();
                    Kettle.Log.Warn($"[Services] {backend.Name} host didn't start; hosting on the LAN");
                }
            }
            return CreateLanSession(options);
        }

        IHostSession CreateLanSession(SessionOptions options)
        {
            var m = RequireManager();
            var transport = m.NetworkConfig.NetworkTransport as UnityTransport ?? m.GetComponent<UnityTransport>() ?? m.gameObject.AddComponent<UnityTransport>();
            m.NetworkConfig.NetworkTransport = transport;
            ushort basePort = HostPort != 0 ? HostPort : transport.ConnectionData.Port != 0 ? transport.ConnectionData.Port : (ushort)RoomCode.DefaultPort;
            bool loopback = System.Net.IPAddress.TryParse(HostListenAddress, out var listenIp) && System.Net.IPAddress.IsLoopback(listenIp);
            m.MaxRemoteClients = Math.Max(1, options.MaxPlayers - 1);
            bool started = false;
            ushort port = basePort;
            for (int i = 0; i < 10 && !started; i++)
            {
                port = (ushort)(basePort + i);
                transport.SetConnectionData(transport.ConnectionData.Address ?? "127.0.0.1", port, HostListenAddress);
                started = m.StartHost();
            }
            if (!started) throw new SessionException("Couldn't open a room on this machine (no free UDP port near " + basePort + ").", SessionError.NetworkSetupFailed);
            var ip = loopback ? listenIp : RoomCode.LocalLanAddress();   // a loopback room is only reachable from this machine
            var session = new DirectSession
            {
                Id = Guid.NewGuid().ToString("N"),
                Code = RoomCode.Encode(ip, m.ListeningPort),
                Name = options.Name ?? "Room",
                IsHost = true,
                MaxPlayers = options.MaxPlayers,
            };
            sessions[session.Id] = session;
            Kettle.Log.Info($"[Services] Hosting room {session.Code} at {ip}:{m.ListeningPort}.");
            return session;
        }

        public async Task<ISession> JoinSessionByCodeAsync(string code, JoinSessionOptions options = null)
        {
            var backend = Rooms;
            string clean = (code ?? "").Replace(" ", "").Replace("-", "").Trim().ToUpperInvariant();
            // a service's room first (an address-like code is always LAN), then the LAN code
            if (backend != null && backend.Available && !clean.Contains('.') && !clean.Contains(':'))
            {
                RequireManager();
                bool found = false;
                try { found = await backend.TryJoinAsync(clean); }
                catch (Exception e) { Kettle.Log.Warn($"[Services] {backend.Name} lookup of {clean} failed ({e.Message})"); }
                if (found)
                {
                    Kettle.Log.Info($"[Services] Joining room {clean} through {backend.Name}.");
                    try { return await StartJoin(clean, backend.Name); }
                    catch (SessionException) { NetworkManager.TransportOverride = null; backend.Leave(); throw; }
                }
            }
            return await JoinLanSession(code);
        }

        Task<ISession> JoinLanSession(string code)
        {
            var m = RequireManager();
            if (!RoomCode.TryDecode(code, out string address, out int port))
                throw new SessionException($"\"{code}\" isn't a room code.", SessionError.InvalidJoinCode);
            var transport = m.NetworkConfig.NetworkTransport as UnityTransport ?? m.GetComponent<UnityTransport>() ?? m.gameObject.AddComponent<UnityTransport>();
            m.NetworkConfig.NetworkTransport = transport;
            transport.SetConnectionData(address, (ushort)port);

            var tcs = new TaskCompletionSource<ISession>();
            var session = new DirectSession { Id = code, Code = code, Name = "Room", IsHost = false, MaxPlayers = 8 };
            Action<bool, string> handler = null;
            handler = (ok, reason) =>
            {
                m.ClientJoinResult -= handler;
                if (ok) { sessions[session.Id] = session; tcs.TrySetResult(session); }
                else tcs.TrySetException(new SessionException($"Couldn't reach room {code} ({address}:{port}): {reason}.", SessionError.SessionNotFound));
            };
            m.ClientJoinResult += handler;
            Kettle.Log.Info($"[Services] Joining room {code} at {address}:{port}.");
            if (!m.StartClient())
            {
                m.ClientJoinResult -= handler;
                throw new SessionException("Couldn't start the network client.", SessionError.NetworkSetupFailed);
            }
            return tcs.Task;
        }

        /// <summary>Starts the client on the transport a backend set and completes when the host has synchronized us.</summary>
        Task<ISession> StartJoin(string code, string via)
        {
            var m = RequireManager();
            var tcs = new TaskCompletionSource<ISession>();
            var session = new DirectSession { Id = code, Code = code, Name = "Room", IsHost = false, MaxPlayers = 8 };
            Action<bool, string> handler = null;
            handler = (ok, reason) =>
            {
                m.ClientJoinResult -= handler;
                if (ok) { sessions[session.Id] = session; tcs.TrySetResult(session); }
                else tcs.TrySetException(new SessionException($"Couldn't reach room {code} through {via}: {reason}.", SessionError.SessionNotFound));
            };
            m.ClientJoinResult += handler;
            if (!m.StartClient())
            {
                m.ClientJoinResult -= handler;
                throw new SessionException("Couldn't start the network client.", SessionError.NetworkSetupFailed);
            }
            return tcs.Task;
        }

        public Task<ISession> JoinSessionByIdAsync(string sessionId, JoinSessionOptions options = null) => JoinSessionByCodeAsync(sessionId, options);

        public async Task<ISession> CreateOrJoinSessionAsync(string sessionId, SessionOptions options)
        {
            try { return await JoinSessionByCodeAsync(sessionId); }
            catch (SessionException) { return await CreateSessionAsync(options); }
        }

        static NetworkManager RequireManager()
        {
            var m = NetworkManager.Singleton;
            if (m == null) throw new SessionException("There is no NetworkManager in the scene.", SessionError.NetworkManagerNotInitialized);
            if (m.IsListening || m.ShutdownInProgress) throw new SessionException("A network session is already running.", SessionError.NetworkSetupFailed);
            return m;
        }
    }
}
