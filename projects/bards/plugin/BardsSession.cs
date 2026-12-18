using Kettle.Compat;
using Unity.Netcode;
using UnityEngine;

namespace Bards.Host
{
    /// <summary>Bards' session flow for the command line (--net-host / --net-join, tools/net-*.ps1): its own Create Room,
    /// Join Room and Leave on the Network Manager's SessionController, and its player for resuming a session (the body
    /// PlayerController moves).</summary>
    static class BardsSession
    {
        public static void Install()
        {
            NetCommandLine.Driver = () => new Driver();
            SessionSnapshot.FindPlayer = Player;
        }

        static Transform Player()
        {
            foreach (var pc in Object.FindObjectsByType<PlayerController>(FindObjectsSortMode.None))
                if (pc && pc.isActiveAndEnabled) return pc.Body ? pc.Body.transform : pc.transform;
            return null;
        }

        sealed class Driver : INetSessionDriver
        {
            static SessionController Session => NetworkManager.Singleton ? NetworkManager.Singleton.GetComponent<SessionController>() : null;
            public bool Ready => Session != null;
            public void Host(string scene) => Session.CreateRoom(scene);
            public void Join(string address) => Session.JoinRoom(address);
            public void Leave() => Session?.Leave();
            public string Describe()
            {
                var s = Session;
                return s == null ? null : $"phase {s.Phase}, room code {s.JoinCode ?? "-"}{(s.Error != null ? ", error: " + s.Error : "")}";
            }
        }
    }
}
