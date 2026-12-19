using System.Runtime.InteropServices;
using Steamworks;

namespace Kettle.Net.Steam;

/// <summary>
/// Steam itself, through Steamworks.NET. Valve's <c>steam_api</c> library is the game's to ship (from its Steamworks
/// SDK; its licence isn't ours to grant) and is touched only when <see cref="TryStart"/> is called, so a game without
/// Steam never loads it. Received messages are read straight from Steam's buffers (no copy into managed structs), so
/// nothing allocates per frame.
/// </summary>
public sealed unsafe class SteamworksNetworking : ISteamNetworking
{
    readonly Callback<SteamNetConnectionStatusChangedCallback_t> status;
    readonly IntPtr[] messages = new IntPtr[64];
    readonly int dataAt, sizeAt, flagsAt;
    CallResult<LobbyCreated_t> creating;
    CallResult<LobbyMatchList_t> listing;
    Action<ulong> created;
    Action<ulong[]> found;
    bool disposed;

    public ulong MySteamId { get; }
    public string MyName { get; }
    public int MaxUnreliable => 1100;
    public event SteamConnectionChanged ConnectionChanged;

    SteamworksNetworking()
    {
        MySteamId = SteamUser.GetSteamID().m_SteamID;
        MyName = SteamFriends.GetPersonaName();
        SteamNetworkingUtils.InitRelayNetworkAccess();
        // Steamworks.NET reads callbacks with Marshal.PtrToStructure(ptr, typeof(T)); ahead of time that works only for
        // structs whose marshalling the compiler saw being used. These calls make it keep it (without them the
        // connection callback throws "missing structure marshalling data" in a NativeAOT build; checked by hand).
        _ = Marshal.SizeOf<SteamNetConnectionStatusChangedCallback_t>() + Marshal.SizeOf<LobbyCreated_t>() + Marshal.SizeOf<LobbyMatchList_t>();
        status = Callback<SteamNetConnectionStatusChangedCallback_t>.Create(OnStatus);
        // where the fields of SteamNetworkingMessage_t are, read once (the struct is Steam's, laid out by its SDK)
        dataAt = (int)Marshal.OffsetOf<SteamNetworkingMessage_t>(nameof(SteamNetworkingMessage_t.m_pData));
        sizeAt = (int)Marshal.OffsetOf<SteamNetworkingMessage_t>(nameof(SteamNetworkingMessage_t.m_cbSize));
        flagsAt = (int)Marshal.OffsetOf<SteamNetworkingMessage_t>(nameof(SteamNetworkingMessage_t.m_nFlags));
    }

    /// <summary>Starts Steam (the Steam client must be running and the game have an app id: launched from Steam, or
    /// <c>SteamAppId</c> set). Null, with the reason, when it can't: no steam_api library, Steam not running…</summary>
    public static ISteamNetworking TryStart(out string why)
    {
        why = null;
        try
        {
            if (!SteamAPI.Init()) { why = "Steam isn't running, or the game has no app id (launch it from Steam)"; return null; }
            return new SteamworksNetworking();
        }
        catch (DllNotFoundException) { why = "Steam's library (steam_api) isn't beside the game"; }
        catch (EntryPointNotFoundException e) { why = "Steam's library is a different version than the game expects: " + e.Message; }
        catch (BadImageFormatException) { why = "Steam's library is for another kind of machine"; }
        return null;
    }

    public void RunCallbacks() => SteamAPI.RunCallbacks();

    // ---- lobbies ----

    public void CreateLobby(int maxMembers, Action<ulong> done)
    {
        created = done;
        creating ??= CallResult<LobbyCreated_t>.Create((r, ioFailure) =>
        {
            var d = created; created = null;
            d?.Invoke(ioFailure || r.m_eResult != EResult.k_EResultOK ? 0 : r.m_ulSteamIDLobby);
        });
        creating.Set(SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypePublic, Math.Max(2, maxMembers)));
    }

    public void SetLobbyData(ulong lobby, string key, string value) => SteamMatchmaking.SetLobbyData(new CSteamID(lobby), key, value);
    public string GetLobbyData(ulong lobby, string key) => SteamMatchmaking.GetLobbyData(new CSteamID(lobby), key);

    public void FindLobbies(string key, string value, Action<ulong[]> done)
    {
        found = done;
        SteamMatchmaking.AddRequestLobbyListStringFilter(key, value, ELobbyComparison.k_ELobbyComparisonEqual);
        SteamMatchmaking.AddRequestLobbyListDistanceFilter(ELobbyDistanceFilter.k_ELobbyDistanceFilterWorldwide);
        listing ??= CallResult<LobbyMatchList_t>.Create((r, ioFailure) =>
        {
            var d = found; found = null;
            var ids = new ulong[ioFailure ? 0 : (int)r.m_nLobbiesMatching];
            for (int i = 0; i < ids.Length; i++) ids[i] = SteamMatchmaking.GetLobbyByIndex(i).m_SteamID;
            d?.Invoke(ids);
        });
        listing.Set(SteamMatchmaking.RequestLobbyList());
    }

    public void LeaveLobby(ulong lobby) => SteamMatchmaking.LeaveLobby(new CSteamID(lobby));

    // ---- sockets ----

    public uint Listen() => SteamNetworkingSockets.CreateListenSocketP2P(0, 0, null).m_HSteamListenSocket;
    public void CloseListen(uint socket) => SteamNetworkingSockets.CloseListenSocket(new HSteamListenSocket(socket));

    public uint Connect(ulong steamId)
    {
        var id = new SteamNetworkingIdentity();
        id.SetSteamID(new CSteamID(steamId));
        return SteamNetworkingSockets.ConnectP2P(ref id, 0, 0, null).m_HSteamNetConnection;
    }

    void OnStatus(SteamNetConnectionStatusChangedCallback_t s)
    {
        var state = s.m_info.m_eState switch
        {
            ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting => SteamConnectionState.Connecting,
            ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected => SteamConnectionState.Connected,
            ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer => SteamConnectionState.ClosedByPeer,
            ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally => SteamConnectionState.Problem,
            _ => (SteamConnectionState)255,
        };
        if ((byte)state == 255) return;
        ConnectionChanged?.Invoke(s.m_hConn.m_HSteamNetConnection, s.m_info.m_hListenSocket.m_HSteamListenSocket, state,
            s.m_info.m_identityRemote.GetSteamID64(), state >= SteamConnectionState.ClosedByPeer ? s.m_info.m_szEndDebug : null);
    }

    public bool Accept(uint connection) => SteamNetworkingSockets.AcceptConnection(new HSteamNetConnection(connection)) == EResult.k_EResultOK;
    public void Close(uint connection, string why, bool linger) => SteamNetworkingSockets.CloseConnection(new HSteamNetConnection(connection), 0, why, linger);

    public bool Send(uint connection, ReadOnlySpan<byte> data, bool reliable)
    {
        fixed (byte* p = data)
            return SteamNetworkingSockets.SendMessageToConnection(new HSteamNetConnection(connection), (IntPtr)p, (uint)data.Length,
                reliable ? Constants.k_nSteamNetworkingSend_Reliable : Constants.k_nSteamNetworkingSend_Unreliable, out _) == EResult.k_EResultOK;
    }

    public int Receive(uint connection, SteamMessageHandler handler)
    {
        int total = 0, n;
        var c = new HSteamNetConnection(connection);
        while ((n = SteamNetworkingSockets.ReceiveMessagesOnConnection(c, messages, messages.Length)) > 0)
        {
            for (int i = 0; i < n; i++)
            {
                byte* m = (byte*)messages[i];
                try
                {
                    var data = new ReadOnlySpan<byte>(*(void**)(m + dataAt), *(int*)(m + sizeAt));
                    handler(connection, data, (*(int*)(m + flagsAt) & Constants.k_nSteamNetworkingSend_Reliable) != 0);
                }
                finally { SteamNetworkingMessage_t.Release(messages[i]); }
            }
            total += n;
            if (n < messages.Length) break;
        }
        return total;
    }

    public int PingMs(uint connection)
    {
        var st = new SteamNetConnectionRealTimeStatus_t();
        var lane = new SteamNetConnectionRealTimeLaneStatus_t();
        return SteamNetworkingSockets.GetConnectionRealTimeStatus(new HSteamNetConnection(connection), ref st, 0, ref lane) == EResult.k_EResultOK ? st.m_nPing : -1;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        status.Dispose();
        creating?.Dispose();
        listing?.Dispose();
        SteamAPI.Shutdown();
    }
}
