using System.Text;

namespace Kettle.Net.Steam;

/// <summary>
/// The netcode's connection layer over Steam: peer to peer through Steam's relay, so nobody forwards ports or types an
/// address. Rooms are found by code: the host opens a public lobby holding its code and Steam id; a player looks the
/// code up and connects to that Steam id. <c>StartClient</c> takes a room code or a Steam id (port ignored).
/// The connection key is the first message on a new connection; the host drops a connection whose key is wrong.
/// Nothing allocates per frame once connected.
/// </summary>
public sealed class SteamTransport : IPeerTransport, IRoomCodes
{
    const byte KeyMark = 0xFE;
    readonly ISteamNetworking steam;
    readonly NetReader reader = new();
    readonly SteamMessageHandler onMessage;
    readonly Dictionary<int, uint> conns = new();       // connection id → Steam connection
    readonly Dictionary<uint, int> ids = new();
    readonly HashSet<uint> keyed = new();               // host side: connections that sent the right key
    readonly List<int> drain = new();
    uint listen, server;
    ulong lobby;
    int nextId = 1, maxConnections;
    string key, wantCode;
    bool running, clientConnected;
    byte[] keyMessage;

    public SteamTransport(ISteamNetworking steam)
    {
        this.steam = steam;
        onMessage = OnMessage;
        steam.ConnectionChanged += OnChanged;
    }

    public bool IsServer { get; private set; }
    public bool IsRunning => running;
    public int LocalPort => 0;
    /// <summary>The room's code once its lobby is open (host), or the code being joined.</summary>
    public string RoomCode { get; private set; }
    /// <summary>The host's Steam id (a player, once the room is found).</summary>
    public ulong HostSteamId { get; private set; }
    public event Action<int> Connected;
    public event Action<int, string> Disconnected;
    public event Action<int, NetReader, NetDelivery> Received;
    public event Action<string> Failed;
    /// <summary>The room's lobby is open and its code can be shown.</summary>
    public event Action<string> RoomOpened;

    public bool StartServer(string listenAddress, int port, int maxConnections, string connectionKey)
    {
        Shutdown();
        IsServer = true;
        key = connectionKey;
        this.maxConnections = maxConnections;
        listen = steam.Listen();
        running = listen != 0;
        if (!running) { Failed?.Invoke("Steam wouldn't listen"); return false; }
        string code = NewCode();
        steam.CreateLobby(maxConnections + 1, id =>
        {
            if (!running) { if (id != 0) steam.LeaveLobby(id); return; }
            if (id == 0) { Failed?.Invoke("Steam didn't open a lobby: the room has no code (players can still join by Steam id)"); return; }
            lobby = id;
            steam.SetLobbyData(id, "kettle", "1");
            steam.SetLobbyData(id, "code", code);
            steam.SetLobbyData(id, "host", steam.MySteamId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            RoomCode = code;
            Log.Info($"net: Steam room {code} open (lobby {id})");
            RoomOpened?.Invoke(code);
        });
        Log.Info($"net: hosting through Steam as {steam.MyName} ({steam.MySteamId})");
        return true;
    }

    /// <summary><paramref name="address"/>: a room code, or the host's Steam id.</summary>
    public bool StartClient(string address, int port, string connectionKey)
    {
        Shutdown();
        IsServer = false;
        key = connectionKey;
        keyMessage = new byte[1 + Encoding.UTF8.GetByteCount(key)];
        keyMessage[0] = KeyMark;
        Encoding.UTF8.GetBytes(key, 0, key.Length, keyMessage, 1);
        running = true;
        if (ulong.TryParse(address, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out ulong host) && host > 1UL << 52)
            return Dial(host);
        wantCode = Normalize(address);
        if (wantCode == null) { running = false; Failed?.Invoke($"\"{address}\" isn't a room code"); return false; }
        RoomCode = wantCode;
        steam.FindLobbies("code", wantCode, found =>
        {
            if (!running) return;
            foreach (var l in found)
                if (steam.GetLobbyData(l, "kettle") == "1" && ulong.TryParse(steam.GetLobbyData(l, "host"), out ulong h)) { Dial(h); return; }
            running = false;
            Disconnected?.Invoke(0, $"no room {wantCode} on Steam");
        });
        Log.Info($"net: looking for Steam room {wantCode}");
        return true;
    }

    bool Dial(ulong host)
    {
        HostSteamId = host;
        server = steam.Connect(host);
        if (server == 0) { running = false; Failed?.Invoke($"Steam couldn't connect to {host}"); return false; }
        Log.Info($"net: connecting through Steam to {host}");
        return true;
    }

    void OnChanged(uint c, uint socket, SteamConnectionState state, ulong peer, string why)
    {
        switch (state)
        {
            case SteamConnectionState.Connecting:
                if (IsServer && socket == listen && listen != 0)
                {
                    if (ids.Count >= maxConnections) { steam.Close(c, "the room is full", false); break; }
                    steam.Accept(c);
                }
                break;
            case SteamConnectionState.Connected:
                if (IsServer) { if (socket == listen && !ids.ContainsKey(c)) { int id = nextId++; ids[c] = id; conns[id] = c; } }
                else if (c == server && !clientConnected)
                {
                    clientConnected = true;
                    steam.Send(server, keyMessage, reliable: true);
                    Connected?.Invoke(0);
                }
                break;
            case SteamConnectionState.ClosedByPeer:
            case SteamConnectionState.Problem:
                steam.Close(c, null, false);
                if (IsServer)
                {
                    if (ids.Remove(c, out int id))
                    {
                        conns.Remove(id);
                        if (keyed.Remove(c)) Disconnected?.Invoke(id, why ?? state.ToString());
                    }
                }
                else if (c == server)
                {
                    server = 0;
                    running = false;
                    bool was = clientConnected;
                    clientConnected = false;
                    Disconnected?.Invoke(0, (was ? "" : "couldn't connect: ") + (why ?? state.ToString()));
                }
                break;
        }
    }

    public void Poll()
    {
        if (!running) return;
        steam.RunCallbacks();
        if (IsServer)
        {
            drain.Clear();
            foreach (var id in conns.Keys) drain.Add(id);
            foreach (var id in drain) if (conns.TryGetValue(id, out var c)) steam.Receive(c, onMessage);
        }
        else if (server != 0 && clientConnected) steam.Receive(server, onMessage);
    }

    void OnMessage(uint c, ReadOnlySpan<byte> data, bool reliable)
    {
        if (!IsServer) { Deliver(0, data, reliable); return; }
        if (!ids.TryGetValue(c, out int id)) return;
        if (!keyed.Contains(c))
        {
            // the first message is the key: anything else, or the wrong key, and the connection is dropped
            if (data.Length > 0 && data[0] == KeyMark && Encoding.UTF8.GetString(data[1..]) == key)
            {
                keyed.Add(c);
                Connected?.Invoke(id);
            }
            else { Log.Warn($"net: dropped a Steam connection with the wrong key"); Drop(id, c, "wrong key"); }
            return;
        }
        Deliver(id, data, reliable);
    }

    byte[] buffer = new byte[2048];

    void Deliver(int id, ReadOnlySpan<byte> data, bool reliable)
    {
        if (data.Length > buffer.Length) buffer = new byte[Math.Max(data.Length, buffer.Length * 2)];
        data.CopyTo(buffer);
        reader.SetSource(buffer, 0, data.Length);
        try { Received?.Invoke(id, reader, reliable ? NetDelivery.Reliable : NetDelivery.Unreliable); }
        catch (Exception e) { Log.Error("net: receive: " + e); }
    }

    public void Send(int connectionId, byte[] data, int length, NetDelivery delivery)
    {
        uint c = IsServer ? (conns.TryGetValue(connectionId, out var x) && keyed.Contains(x) ? x : 0) : (clientConnected ? server : 0);
        if (c != 0) steam.Send(c, data.AsSpan(0, length), delivery == NetDelivery.Reliable);
    }

    public int MaxUnreliableSize(int connectionId) => steam.MaxUnreliable;

    public double RoundTripSeconds(int connectionId)
    {
        uint c = IsServer ? conns.GetValueOrDefault(connectionId) : server;
        int ms = c != 0 ? steam.PingMs(c) : -1;
        return ms < 0 ? 0 : ms / 1000.0;
    }

    void Drop(int id, uint c, string why)
    {
        steam.Close(c, why, true);
        ids.Remove(c);
        conns.Remove(id);
        if (keyed.Remove(c)) Disconnected?.Invoke(id, why);
    }

    public void Disconnect(int connectionId)
    {
        if (IsServer) { if (conns.TryGetValue(connectionId, out var c)) Drop(connectionId, c, "kicked"); }
        else if (server != 0) { steam.Close(server, "left", true); server = 0; clientConnected = false; running = false; }
    }

    public void Shutdown()
    {
        foreach (var c in conns.Values) steam.Close(c, "the host left", true);
        conns.Clear(); ids.Clear(); keyed.Clear();
        if (server != 0) steam.Close(server, "left", true);
        if (listen != 0) steam.CloseListen(listen);
        if (lobby != 0) steam.LeaveLobby(lobby);
        server = listen = 0;
        lobby = 0;
        running = clientConnected = false;
        RoomCode = null;
    }

    // ---- room codes: six characters of Crockford's base 32, as LAN codes are typed ----

    const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    static string NewCode()
    {
        Span<char> c = stackalloc char[6];
        for (int i = 0; i < c.Length; i++) c[i] = Alphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new string(c);
    }

    /// <summary>A typed code as stored (upper case; O→0, I/L→1, U→V; spaces and dashes dropped), or null.</summary>
    public static string Normalize(string typed)
    {
        if (string.IsNullOrWhiteSpace(typed)) return null;
        var sb = new StringBuilder();
        foreach (char raw in typed.Trim().ToUpperInvariant())
        {
            if (raw is ' ' or '-') continue;
            char c = raw switch { 'O' => '0', 'I' => '1', 'L' => '1', 'U' => 'V', _ => raw };
            if (Alphabet.IndexOf(c) < 0) return null;
            sb.Append(c);
        }
        return sb.Length == 6 ? sb.ToString() : null;
    }
}
