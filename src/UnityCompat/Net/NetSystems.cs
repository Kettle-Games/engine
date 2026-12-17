using System;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>
    /// Engine-facing hooks of the networking compat layer.
    /// <list type="bullet">
    /// <item><see cref="Init"/>: call once at startup (NetworkManager.Awake also calls it). Runs the running
    /// NetworkManager on the player loop: receive in <see cref="PlayerLoop.EarlyUpdate"/>, send on the network tick in
    /// <see cref="PlayerLoop.EndOfFrame"/>; closes the socket on quit.</item>
    /// <item><see cref="PrefabResolver"/>: GlobalObjectIdHash → prefab GameObject, for spawns whose prefab is not in
    /// the NetworkManager's prefab lists (normally the lists, filled from DefaultNetworkPrefabs.asset, cover it).</item>
    /// <item><see cref="ScriptGuids"/>: NGO's script GUIDs (as referenced by m_Script in Bards' scenes/prefabs) → types.</item>
    /// </list>
    /// </summary>
    public static class NetSystems
    {
        static bool initialized;

        /// <summary>Finds a network prefab by the GlobalObjectIdHash of its NetworkObject. Set by the asset system.</summary>
        public static Func<uint, GameObject> PrefabResolver;

        /// <summary>m_Script GUIDs of the Netcode package's components used by Bards' scenes, prefabs and assets.</summary>
        public static readonly IReadOnlyDictionary<string, Type> ScriptGuids = new Dictionary<string, Type>
        {
            ["593a2fe42fa9d37498c96f9a383b6521"] = typeof(NetworkManager),
            ["6960e84d07fb87f47956e7a81d71c4e6"] = typeof(UnityTransport),
            ["d5a57f767e5e46a458fc5d3c628d0cbb"] = typeof(NetworkObject),
            ["e651dbb3fbac04af2b8f5abf007ddc23"] = typeof(NetworkPrefabsList),
            ["e96cb6065543e43c4a752faaa1468eb1"] = typeof(NetworkTransform),
        };

        /// <summary>Where Create Room (the Unity Services stand-in) listens: "0.0.0.0" (every interface, LAN play; the
        /// default) or "127.0.0.1" (this machine only: tests, which must not trigger a firewall prompt).</summary>
        public static string HostListenAddress
        {
            get => Unity.Services.Multiplayer.MultiplayerService.HostListenAddress;
            set => Unity.Services.Multiplayer.MultiplayerService.HostListenAddress = value;
        }

        public static void Init()
        {
            if (initialized) return;
            initialized = true;
            PlayerLoop.EarlyUpdate += EarlyUpdate;
            PlayerLoop.EndOfFrame += EndOfFrame;
            Application.quitting += OnQuit;
            NetCommandLine.Init();
        }

        static void EarlyUpdate() => NetworkManager.Running?.NetworkEarlyUpdate();
        static void EndOfFrame() => NetworkManager.Running?.NetworkEndOfFrame();

        static void OnQuit()
        {
            var m = NetworkManager.Running;
            if (m == null) return;
            m.Shutdown();
            m.NetworkEarlyUpdate();   // runs the deferred shutdown now: despawns, closes the socket
        }

        /// <summary>A prefab asset GameObject made in code (not in any scene, inactive until instantiated) — for tools and tests.</summary>
        public static GameObject NewPrefabAsset(string name) => new GameObject(name, new Transform(), true);

        /// <summary>Sets a NetworkObject's GlobalObjectIdHash (normally from YAML) — for tools and tests.</summary>
        public static void SetGlobalObjectIdHash(NetworkObject no, uint hash) => no.GlobalObjectIdHash = hash;
    }
}
