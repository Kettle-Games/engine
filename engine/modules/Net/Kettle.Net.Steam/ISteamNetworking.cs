namespace Kettle.Net.Steam;

public enum SteamConnectionState : byte { Connecting, Connected, ClosedByPeer, Problem }

/// <summary>A connection's state changed: <paramref name="listenSocket"/> is the listen socket it arrived on (0 for one
/// this machine opened), <paramref name="peer"/> the Steam id at the other end.</summary>
public delegate void SteamConnectionChanged(uint connection, uint listenSocket, SteamConnectionState state, ulong peer, string why);

/// <summary>One received message; <paramref name="data"/> is valid only during the call.</summary>
public delegate void SteamMessageHandler(uint connection, ReadOnlySpan<byte> data, bool reliable);

/// <summary>
/// The few Steam calls the Steam transport and room codes need: lobbies (to find a room by its code) and Steam
/// Networking Sockets peer to peer (virtual port 0, through Steam's relay, which authenticates both ends). Results and
/// state changes arrive from <see cref="RunCallbacks"/>, on the caller's thread, as with Steam itself.
/// <see cref="SteamworksNetworking"/> is Steam; <see cref="LoopbackSteam"/> stands in for it in checks.
/// </summary>
public interface ISteamNetworking : IDisposable
{
    ulong MySteamId { get; }
    string MyName { get; }
    void RunCallbacks();

    /// <summary>A public lobby for up to <paramref name="maxMembers"/>; <paramref name="created"/> gets its id (0: failed).</summary>
    void CreateLobby(int maxMembers, Action<ulong> created);
    void SetLobbyData(ulong lobby, string key, string value);
    string GetLobbyData(ulong lobby, string key);
    /// <summary>Lobbies anywhere in the world whose data <paramref name="key"/> is <paramref name="value"/>.</summary>
    void FindLobbies(string key, string value, Action<ulong[]> found);
    void LeaveLobby(ulong lobby);

    /// <summary>Listens for peer-to-peer connections (virtual port 0); 0 when it can't.</summary>
    uint Listen();
    void CloseListen(uint socket);
    /// <summary>Connects to a Steam user's listen socket; 0 when it can't.</summary>
    uint Connect(ulong steamId);
    event SteamConnectionChanged ConnectionChanged;
    bool Accept(uint connection);
    void Close(uint connection, string why, bool linger);
    bool Send(uint connection, ReadOnlySpan<byte> data, bool reliable);
    /// <summary>Hands each waiting message to <paramref name="handler"/>; returns how many.</summary>
    int Receive(uint connection, SteamMessageHandler handler);
    /// <summary>Round trip in milliseconds (-1 when unknown).</summary>
    int PingMs(uint connection);
    /// <summary>Largest unreliable message (Steam's is 1200 bytes, less its framing).</summary>
    int MaxUnreliable { get; }
}
