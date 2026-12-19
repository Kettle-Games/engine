using System.Buffers;

namespace Kettle.Net.Steam;

/// <summary>
/// Steam in one process, for checks (Steam isn't on CI machines): a <see cref="Cloud"/> holds the users, lobbies and
/// connections; each <see cref="LoopbackSteam"/> is one signed-in user. It behaves as Steam does where the transport
/// relies on it: results and connection changes arrive only from <see cref="RunCallbacks"/>; a connection is
/// Connecting until the listener accepts it; messages keep their order and reliability; closing tells the other end.
/// It doesn't lose or delay anything (the transport's network simulation does that); buffers are pooled, so a
/// steady stream of messages allocates nothing.
/// </summary>
public sealed class LoopbackSteam : ISteamNetworking
{
    /// <summary>Everyone's shared Steam.</summary>
    public sealed class Cloud
    {
        internal readonly object Gate = new();
        internal readonly Dictionary<ulong, Lobby> Lobbies = new();
        internal readonly Dictionary<ulong, (LoopbackSteam who, uint socket)> Listening = new();
        internal readonly Dictionary<uint, Conn> Conns = new();
        internal ulong NextUser = 76561197960265728UL + 1000, NextLobby = 0x0186000000000000UL + 1;
        internal uint NextHandle = 1;
        /// <summary>Lobby searches that found something / found nothing (checks read these).</summary>
        public int Searches;
        public int LobbyCount { get { lock (Gate) return Lobbies.Count; } }
    }

    internal sealed class Lobby
    {
        public ulong Owner;
        public int Max;
        public readonly Dictionary<string, string> Data = new();
        public readonly List<ulong> Members = new();
    }

    internal sealed class Conn
    {
        public uint Handle, Other, ListenSocket;
        public LoopbackSteam Owner;
        public ulong Peer;
        public bool Accepted, Closed;
        public readonly Queue<(byte[] buf, int len, bool reliable)> Inbox = new();
    }

    readonly Cloud cloud;
    readonly Queue<Action> callbacks = new();
    readonly List<Action> running = new();
    uint listenSocket;

    public ulong MySteamId { get; }
    public string MyName { get; }
    public int MaxUnreliable => 1100;
    public event SteamConnectionChanged ConnectionChanged;
    /// <summary>Messages sent by this user (checks read it).</summary>
    public int Sent;

    public LoopbackSteam(Cloud cloud, string name)
    {
        this.cloud = cloud;
        MyName = name;
        lock (cloud.Gate) MySteamId = cloud.NextUser++;
    }

    void Later(Action a) { lock (callbacks) callbacks.Enqueue(a); }

    public void RunCallbacks()
    {
        lock (callbacks)
        {
            if (callbacks.Count == 0) return;
            running.AddRange(callbacks);
            callbacks.Clear();
        }
        foreach (var a in running) a();
        running.Clear();
    }

    // ---- lobbies ----

    public void CreateLobby(int maxMembers, Action<ulong> created)
    {
        ulong id;
        lock (cloud.Gate)
        {
            id = cloud.NextLobby++;
            var l = new Lobby { Owner = MySteamId, Max = maxMembers };
            l.Members.Add(MySteamId);
            cloud.Lobbies[id] = l;
        }
        Later(() => created(id));
    }

    public void SetLobbyData(ulong lobby, string key, string value)
    {
        lock (cloud.Gate) if (cloud.Lobbies.TryGetValue(lobby, out var l) && l.Owner == MySteamId) l.Data[key] = value;
    }

    public string GetLobbyData(ulong lobby, string key)
    {
        lock (cloud.Gate) return cloud.Lobbies.TryGetValue(lobby, out var l) && l.Data.TryGetValue(key, out var v) ? v : "";
    }

    public void FindLobbies(string key, string value, Action<ulong[]> found)
    {
        ulong[] hits;
        lock (cloud.Gate)
        {
            hits = cloud.Lobbies.Where(l => l.Value.Data.TryGetValue(key, out var v) && v == value).Select(l => l.Key).ToArray();
            cloud.Searches++;
        }
        Later(() => found(hits));
    }

    public void LeaveLobby(ulong lobby)
    {
        lock (cloud.Gate)
        {
            if (!cloud.Lobbies.TryGetValue(lobby, out var l)) return;
            l.Members.Remove(MySteamId);
            if (l.Members.Count == 0) cloud.Lobbies.Remove(lobby);
            else if (l.Owner == MySteamId) l.Owner = l.Members[0];
        }
    }

    // ---- sockets ----

    public uint Listen()
    {
        lock (cloud.Gate)
        {
            if (cloud.Listening.ContainsKey(MySteamId)) return 0;
            listenSocket = cloud.NextHandle++;
            cloud.Listening[MySteamId] = (this, listenSocket);
            return listenSocket;
        }
    }

    public void CloseListen(uint socket)
    {
        lock (cloud.Gate) if (cloud.Listening.TryGetValue(MySteamId, out var l) && l.socket == socket) cloud.Listening.Remove(MySteamId);
        listenSocket = 0;
    }

    public uint Connect(ulong steamId)
    {
        Conn mine;
        lock (cloud.Gate)
        {
            mine = new Conn { Handle = cloud.NextHandle++, Owner = this, Peer = steamId };
            cloud.Conns[mine.Handle] = mine;
            if (!cloud.Listening.TryGetValue(steamId, out var host))
            {
                mine.Closed = true;
                Later(() => ConnectionChanged?.Invoke(mine.Handle, 0, SteamConnectionState.Problem, steamId, "nobody is listening at that Steam id"));
                return mine.Handle;
            }
            var theirs = new Conn { Handle = cloud.NextHandle++, Owner = host.who, Peer = MySteamId, ListenSocket = host.socket, Other = mine.Handle };
            mine.Other = theirs.Handle;
            cloud.Conns[theirs.Handle] = theirs;
            host.who.Later(() => host.who.ConnectionChanged?.Invoke(theirs.Handle, theirs.ListenSocket, SteamConnectionState.Connecting, theirs.Peer, null));
        }
        Later(() => ConnectionChanged?.Invoke(mine.Handle, 0, SteamConnectionState.Connecting, steamId, null));
        return mine.Handle;
    }

    public bool Accept(uint connection)
    {
        lock (cloud.Gate)
        {
            if (!cloud.Conns.TryGetValue(connection, out var c) || c.Owner != this || c.Closed || c.Accepted) return false;
            c.Accepted = true;
            Later(() => ConnectionChanged?.Invoke(c.Handle, c.ListenSocket, SteamConnectionState.Connected, c.Peer, null));
            if (cloud.Conns.TryGetValue(c.Other, out var o) && !o.Closed)
            {
                o.Accepted = true;
                o.Owner.Later(() => o.Owner.ConnectionChanged?.Invoke(o.Handle, 0, SteamConnectionState.Connected, o.Peer, null));
            }
            return true;
        }
    }

    public void Close(uint connection, string why, bool linger)
    {
        lock (cloud.Gate)
        {
            if (!cloud.Conns.Remove(connection, out var c)) return;
            c.Closed = true;
            while (c.Inbox.Count > 0) ArrayPool<byte>.Shared.Return(c.Inbox.Dequeue().buf);
            if (cloud.Conns.TryGetValue(c.Other, out var o) && !o.Closed)
            {
                o.Closed = true;   // it can still read what arrived before
                o.Owner.Later(() => o.Owner.ConnectionChanged?.Invoke(o.Handle, o.ListenSocket, SteamConnectionState.ClosedByPeer, o.Peer, why ?? "closed by the other side"));
            }
        }
    }

    public bool Send(uint connection, ReadOnlySpan<byte> data, bool reliable)
    {
        lock (cloud.Gate)
        {
            if (!cloud.Conns.TryGetValue(connection, out var c) || c.Closed || !c.Accepted) return false;
            if (!cloud.Conns.TryGetValue(c.Other, out var o) || o.Closed) return false;
            var buf = ArrayPool<byte>.Shared.Rent(Math.Max(data.Length, 1));
            data.CopyTo(buf);
            o.Inbox.Enqueue((buf, data.Length, reliable));
            Sent++;
            return true;
        }
    }

    public int Receive(uint connection, SteamMessageHandler handler)
    {
        int n = 0;
        while (true)
        {
            (byte[] buf, int len, bool reliable) m;
            lock (cloud.Gate)
            {
                if (!cloud.Conns.TryGetValue(connection, out var c) || c.Owner != this || !c.Inbox.TryDequeue(out m)) return n;
            }
            n++;
            try { handler(connection, m.buf.AsSpan(0, m.len), m.reliable); }
            finally { ArrayPool<byte>.Shared.Return(m.buf); }
        }
    }

    public int PingMs(uint connection) { lock (cloud.Gate) return cloud.Conns.ContainsKey(connection) ? 0 : -1; }

    public void Dispose()
    {
        lock (cloud.Gate)
        {
            foreach (var c in cloud.Conns.Values.Where(c => c.Owner == this).ToList()) Close(c.Handle, "signed out", false);
            if (listenSocket != 0) CloseListen(listenSocket);
            foreach (var l in cloud.Lobbies.Where(l => l.Value.Members.Contains(MySteamId)).Select(l => l.Key).ToList()) LeaveLobby(l);
        }
    }
}
