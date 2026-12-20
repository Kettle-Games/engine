using Kettle.Net;
using Kettle.Net.Steam;

namespace Kettle.Checks;

/// <summary>Room codes through Unity's NetworkManager, one way for every connection: <c>RoomCode</c> to show and
/// <c>JoinRoom(code)</c> to join, over a LAN (UDP) and through Steam (a loopback Steam).</summary>
static class NetRoomChecks
{
    [Check("netcode-rooms", Order = 73)]
    static void Rooms()
    {
        // codes: every private LAN address on the default port fits Bards' 6-character join field; others are longer
        foreach (var (ip, port, chars) in new[] { ("192.168.1.20", 7777, 6), ("10.4.200.7", 7777, 6), ("172.16.0.1", 7777, 6), ("172.31.255.254", 7777, 6),
            ("10.255.255.255", 7777, 6), ("127.0.0.1", 7777, 6), ("172.32.0.1", 7777, 7), ("8.8.8.8", 7777, 7), ("10.0.0.2", 7778, 10) })
        {
            string coded = RoomCode.Encode(System.Net.IPAddress.Parse(ip), port);
            Expect.Equal(chars, coded.Length, $"{ip}:{port} is {chars} characters ({coded})");
            Expect.That(RoomCode.TryDecode(coded, out string back, out int backPort) && back == ip && backPort == port, $"{coded} decodes to {ip}:{port} ({back}:{backPort})");
            Expect.That(RoomCode.TryDecode(coded.ToLowerInvariant().Insert(3, " "), out back, out _) && back == ip, $"{coded} typed in lower case with a space");
        }

        // a LAN room: the host's code holds its address and port; a typed address works too
        var (a, host) = NetChecks.Machine();
        var (b, bo) = NetChecks.Machine();
        string lan;
        try
        {
            host.Manager.Port = 0;
            Expect.That(host.Manager.StartHost(), "hosts: " + host.Manager.DisconnectReason);
            string code = lan = host.Manager.RoomCode;
            Expect.That(code != null && RoomCode.TryDecode(code, out _, out int port) && port == host.Port, $"the host's code names its port: {code}");
            Expect.That(!bo.Manager.JoinRoom("!!"), "a code that isn't one is refused");
            Expect.That(bo.Manager.DisconnectReason.Contains("isn't a room code"), "and says so: " + bo.Manager.DisconnectReason);
            Expect.That(bo.Manager.JoinRoom($"127.0.0.1:{host.Port}"), "joins by a typed address: " + bo.Manager.DisconnectReason);
            for (int i = 0; i < 300 && !bo.Manager.IsConnectedClient; i++) { a.Step(); b.Step(); Thread.Sleep(2); }
            Expect.That(bo.Manager.IsConnectedClient, "bo is in the LAN room: " + bo.Describe());
            Expect.Equal($"127.0.0.1:{host.Port}", bo.Manager.RoomCode, "a player's code is the one it joined");
            bo.Manager.Shutdown();
            Expect.Equal(null, bo.Manager.RoomCode, "no code once it leaves");
        }
        finally { bo.Shutdown(); host.Shutdown(); }

        // a Steam room: the same calls, with Steam as the manager's transport
        var cloud = new LoopbackSteam.Cloud();
        var ada = new LoopbackSteam(cloud, "ada");
        var cy = new LoopbackSteam(cloud, "cy");
        var (c, steamHost) = NetChecks.Machine();
        var (d, steamPlayer) = NetChecks.Machine();
        steamHost.Manager.Transport = () => new SteamTransport(ada);
        steamPlayer.Manager.Transport = () => new SteamTransport(cy);
        try
        {
            Expect.That(steamHost.Manager.StartHost(), "hosts through Steam: " + steamHost.Manager.DisconnectReason);
            for (int i = 0; i < 300 && steamHost.Manager.RoomCode == null; i++) { c.Step(); d.Step(); }
            string code = steamHost.Manager.RoomCode;
            Expect.That(code != null, "the Steam room's code arrives once its lobby opens");
            string typed = code[..3].ToLowerInvariant() + " " + code[3..];
            Expect.That(steamPlayer.Manager.JoinRoom(typed), $"cy types \"{typed}\": " + steamPlayer.Manager.DisconnectReason);
            for (int i = 0; i < 300 && !steamPlayer.Manager.IsConnectedClient; i++) { c.Step(); d.Step(); }
            Expect.That(steamPlayer.Manager.IsConnectedClient, "cy is in the Steam room: " + steamPlayer.Describe());
            Expect.Equal(code, steamPlayer.Manager.RoomCode, "and shows its code");
            Note.Add($"LAN room {lan} also joined by a typed address; Steam room {code} joined as \"{typed}\"; a bad code refused");
        }
        finally { steamPlayer.Shutdown(); steamHost.Shutdown(); }

        // a game's own Host and Join buttons (Bards' SessionController: HostRoom, RoomCode, JoinRoom) when the player
        // runs with Steam: it sets the default transport before the game starts, and every manager takes it
        var eve = new LoopbackSteam(cloud, "eve");
        var fay = new LoopbackSteam(cloud, "fay");
        LoopbackSteam who = eve;   // which machine's Steam the next transport is on (in one process here)
        NetworkManager.DefaultTransport = () => new SteamTransport(who);
        var (e, gameHost) = NetChecks.Machine();
        var (f, gamePlayer) = NetChecks.Machine();
        NetworkManager.DefaultTransport = null;
        try
        {
            Expect.That(gameHost.Manager.Transport != null && gamePlayer.Manager.Transport != null, "managers made after the player chose Steam use it");
            Expect.That(gameHost.Manager.HostRoom(8), "Host Game: " + gameHost.Manager.DisconnectReason);
            Expect.Equal(null, gameHost.Manager.RoomCode, "no code until Steam opens the lobby (the menu shows it when it comes)");
            for (int i = 0; i < 300 && gameHost.Manager.RoomCode == null; i++) { e.Step(); f.Step(); }
            string code = gameHost.Manager.RoomCode;
            Expect.That(code is { Length: 6 }, "a six-character code, for Bards' six-letter Join field: " + code);
            who = fay;
            Expect.That(!gamePlayer.Manager.JoinRoom("12345678901"), "a code that isn't one is refused at once");
            Expect.That(gamePlayer.Manager.JoinRoom(code[..3] + " " + code[3..].ToLowerInvariant()), "Join Game with the code read out: " + gamePlayer.Manager.DisconnectReason);
            for (int i = 0; i < 300 && !gamePlayer.Manager.IsConnectedClient; i++) { e.Step(); f.Step(); }
            Expect.That(gamePlayer.Manager.IsConnectedClient, "fay is in eve's room over the relay: " + gamePlayer.Describe());
            Expect.That(gameHost.Manager.ConnectedClientsIds.Count == 2, "the host sees two players");
            Note.Add($"the game's own buttons with Steam as the default: room {code} hosted and joined");
        }
        finally { gamePlayer.Shutdown(); gameHost.Shutdown(); }
    }
}
