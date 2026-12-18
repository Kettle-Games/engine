using System;
using System.Reflection;
using System.Text;
using Unity.Netcode;
using Unity.Services.Multiplayer;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>
    /// Command-line sessions, for running Bards as host and client without touching its menu:
    /// <list type="bullet">
    /// <item><c>--net-host [port]</c>: once the Menu scene is up, presses Bards' own Create Room
    /// (<c>SessionController.CreateRoom</c>), with the room listening on 127.0.0.1 only (port 7777 by default).
    /// <c>--net-scene Name</c> picks the scene the room plays in (Bards' default, Overworld, otherwise).</item>
    /// <item><c>--net-join 127.0.0.1:port</c> (or a room code): Bards' Join Room (<c>SessionController.JoinRoom</c>).</item>
    /// <item><c>--net-status N</c>: every N frames (default 300) log the session: clients, spawned objects, players
    /// and their owners, message counters.</item>
    /// <item><c>--net-quit-when-alone</c>: a host quits once every client that joined has left (for scripted runs).</item>
    /// <item><c>--net-leave-at N</c>: at frame N, press Bards' Leave (<c>SessionController.Leave</c>: a clean
    /// disconnect, back to the Menu). <c>--net-rejoin-at M</c>: at frame M, Join Room again with the same address.</item>
    /// <item>Headless runs with a fixed time step are paced to real time while a --net option is given
    /// (<c>--net-realtime false</c> turns it off): network time is wall-clock time, so a game clock racing ahead of it
    /// would make interpolation and timeouts meaningless, and two processes would run at unrelated speeds.</item>
    /// </list>
    /// Everything after the button press is Bards' flow: the Unity Services stand-ins start the NGO host / client,
    /// the host's NetworkSceneManager loads the game scene, PlayerSpawner spawns a player per client.
    /// The game is started from its first build scene (the Menu), so don't pass <c>--scene</c>.
    /// </summary>
    static class NetCommandLine
    {
        static string hostPort, joinAddress, scene;
        static int statusEvery = 300, frame, startFrame = -1, leaveAt = -1, rejoinAt = -1;
        static bool started, pace, quitWhenAlone, hadClient, listedObjects;
        static double paceDt;
        static readonly System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch();
        static readonly Action tick = Tick;

        internal static void Init()
        {
            var o = HostSystems.Options;
            if (o == null) return;
            o.Extra.TryGetValue("net-host", out hostPort);
            o.Extra.TryGetValue("net-join", out joinAddress);
            o.Extra.TryGetValue("net-scene", out scene);
            if (o.Extra.TryGetValue("net-status", out var every) && int.TryParse(every, out int n) && n > 0) statusEvery = n;
            if (o.Extra.TryGetValue("net-leave-at", out var la) && int.TryParse(la, out n) && n > 0) leaveAt = n;
            if (o.Extra.TryGetValue("net-rejoin-at", out var ra) && int.TryParse(ra, out n) && n > 0) rejoinAt = n;
            if (hostPort == null && joinAddress == null) return;
            if (hostPort != null && joinAddress != null) { Log.Error("[net-cli] --net-host and --net-join together; hosting."); joinAddress = null; }

            // Local test sessions never listen beyond this machine.
            MultiplayerService.HostListenAddress = "127.0.0.1";
            if (hostPort != null && hostPort != "true")
            {
                if (ushort.TryParse(hostPort, out var p)) MultiplayerService.HostPort = p;
                else Log.Error($"[net-cli] --net-host {hostPort}: not a port; using the default.");
            }
            if (joinAddress == "true") joinAddress = "127.0.0.1";
            quitWhenAlone = o.Extra.ContainsKey("net-quit-when-alone");
            NetworkManager.TraceFirstMessages = true;
            pace = o.Headless && o.FixedDeltaTime > 0 && !(o.Extra.TryGetValue("net-realtime", out var rt) && rt == "false");
            paceDt = o.FixedDeltaTime;
            PlayerLoop.EarlyUpdate += tick;
        }

        static void Tick()
        {
            frame++;
            if (pace) Pace();
            if (!started) TryStart();
            else
            {
                if (frame % statusEvery == 0) LogStatus();
                if (quitWhenAlone) CheckAlone();
                if (frame == leaveAt) PressLeave();
                if (frame == rejoinAt && joinAddress != null) PressJoin();
            }
        }

        static void PressLeave()
        {
            var m = NetworkManager.Singleton;
            var session = m != null ? FindSessionController(m) : null;
            if (session == null) { Log.Error("[net-cli] --net-leave-at: no SessionController."); return; }
            LogStatus();
            Log.Info($"[net-cli] Leave (frame {frame}).");
            try { session.GetType().GetMethod("Leave", BindingFlags.Public | BindingFlags.Instance)!.Invoke(session, null); }
            catch (TargetInvocationException e) { Log.Exception(e.InnerException ?? e, "[net-cli] Leave"); }
        }

        static void PressJoin()
        {
            var m = NetworkManager.Singleton;
            var session = m != null ? FindSessionController(m) : null;
            if (session == null) { Log.Error("[net-cli] --net-rejoin-at: no SessionController."); return; }
            Log.Info($"[net-cli] Join Room {joinAddress} again (frame {frame}).");
            try { session.GetType().GetMethod("JoinRoom", BindingFlags.Public | BindingFlags.Instance)!.Invoke(session, new object[] { joinAddress }); }
            catch (TargetInvocationException e) { Log.Exception(e.InnerException ?? e, "[net-cli] JoinRoom"); }
            LogSessionState(session);
        }

        static void TryStart()
        {
            var manager = NetworkManager.Singleton;
            if (manager == null)
            {
                if (frame == 120) Log.Error("[net-cli] No NetworkManager after 120 frames: start from the Menu scene (no --scene) so Bards' Network Manager object exists.");
                return;
            }
            var session = FindSessionController(manager);
            if (session == null) { Log.Error("[net-cli] The Network Manager object has no SessionController."); started = true; return; }
            if (startFrame < 0) { startFrame = frame; return; }   // let its Start run first
            if (frame - startFrame < 2) return;
            started = true;
            var type = session.GetType();
            try
            {
                if (hostPort != null)
                {
                    Log.Info($"[net-cli] Create Room (127.0.0.1:{(MultiplayerService.HostPort != 0 ? MultiplayerService.HostPort : Kettle.Net.RoomCode.DefaultPort)}, scene {scene ?? "Bards' default"}).");
                    type.GetMethod("CreateRoom", BindingFlags.Public | BindingFlags.Instance)!.Invoke(session, new object[] { scene });
                }
                else
                {
                    Log.Info($"[net-cli] Join Room {joinAddress}.");
                    type.GetMethod("JoinRoom", BindingFlags.Public | BindingFlags.Instance)!.Invoke(session, new object[] { joinAddress });
                }
            }
            catch (TargetInvocationException e) { Log.Exception(e.InnerException ?? e, "[net-cli]"); }
            catch (Exception e) { Log.Exception(e, "[net-cli]"); }
            LogSessionState(session);
            manager.OnClientConnectedCallback += OnClientConnected;
        }

        /// <summary>Late-join evidence: the host logs a digest of the variable state it just sent a joining client, the
        /// client the digest of what it holds once synchronized. Equal digests = the joiner got the current values.</summary>
        static void OnClientConnected(ulong id)
        {
            var m = NetworkManager.Singleton;
            if (m == null) return;
            if (m.IsServer && id != NetworkManager.ServerClientId) Log.Info($"[net-vars] snapshot sent to client {id}: {VarDigest(m, id)}");
            else if (!m.IsServer && id == m.LocalClientId) Log.Info($"[net-vars] synchronized as client {id}: {VarDigest(m, id)}");
        }

        /// <summary>Spawned objects in id order with an FNV-1a hash of the serialized NetworkVariables client `forClient`
        /// may read (what the spawn message carries). Diagnostics only: allocates.</summary>
        static string VarDigest(NetworkManager m, ulong forClient)
        {
            var objects = new System.Collections.Generic.List<NetworkObject>(m.SpawnManager.SpawnedObjectsList);
            objects.Sort((a, b) => a.NetworkObjectId.CompareTo(b.NetworkObjectId));
            var w = new Kettle.Net.NetWriter(1024);
            var fw = new FastBufferWriter(w);
            var per = new StringBuilder(objects.Count * 12);
            uint all = 2166136261;
            int vars = 0;
            foreach (var no in objects)
            {
                uint h = 2166136261;
                var bs = no.ChildBehaviours;
                for (int i = 0; i < bs.Count; i++)
                {
                    var fields = bs[i].NetworkVariableFields;
                    if (fields == null) continue;
                    foreach (var v in fields)
                    {
                        if (v == null || !v.CanClientRead(forClient)) continue;
                        w.Clear();
                        v.WriteField(fw);
                        foreach (byte b in w.Span) h = (h ^ b) * 16777619;
                        vars++;
                    }
                }
                all = (all ^ h) * 16777619;
                per.Append(" #").Append(no.NetworkObjectId).Append(':').Append(h.ToString("x8"));
            }
            return $"{objects.Count} objects, {vars} variables, digest {all:x8};{per}";
        }

        /// <summary>Sleeps until wall-clock time catches up with game time (frame × fixed dt). A long frame (scene load)
        /// isn't made up for by racing: the clock restarts if it falls more than half a second behind.</summary>
        static void Pace()
        {
            if (!clock.IsRunning) { clock.Start(); return; }
            double target = paceFrames++ * paceDt;
            double now = clock.Elapsed.TotalSeconds;
            if (now - target > 0.5) { clock.Restart(); paceFrames = 1; return; }
            if (target > now) System.Threading.Thread.Sleep((int)Math.Ceiling((target - now) * 1000));
        }
        static long paceFrames = 1;

        static MonoBehaviour FindSessionController(NetworkManager manager)
        {
            foreach (var b in manager.GetComponents<MonoBehaviour>())
                if (b != null && b.GetType().Name == "SessionController") return b;
            return null;
        }

        static void LogSessionState(MonoBehaviour session)
        {
            var t = session.GetType();
            object phase = t.GetProperty("Phase")?.GetValue(session);
            object code = t.GetProperty("JoinCode")?.GetValue(session);
            object error = t.GetProperty("Error")?.GetValue(session);
            Log.Info($"[net-cli] SessionController: phase {phase}, room code {code ?? "-"}{(error != null ? ", error: " + error : "")}.");
        }

        static void CheckAlone()
        {
            var m = NetworkManager.Singleton;
            if (m == null || !m.IsServer) return;
            int remote = m.ConnectedClientsIds.Count - (m.IsHost ? 1 : 0);
            if (remote > 0) { hadClient = true; return; }
            if (!hadClient) return;
            quitWhenAlone = false;
            LogStatus();
            Log.Info("[net-cli] Every client has left; quitting (--net-quit-when-alone).");
            Application.Quit();
        }

        /// <summary>One status line: diagnostics only, every few seconds.</summary>
        static void LogStatus()
        {
            var m = NetworkManager.Singleton;
            if (m == null) { Log.Info("[net-status] no NetworkManager"); return; }
            var sb = new StringBuilder(256);
            sb.Append("[net-status] frame ").Append(frame).Append(' ');
            if (!m.IsListening) { sb.Append("not listening"); Log.Info(sb.ToString()); return; }
            sb.Append(m.IsHost ? "host" : m.IsServer ? "server" : "client").Append(" id ").Append(m.LocalClientId);
            var session = FindSessionController(m);
            if (session != null) sb.Append(", session ").Append(session.GetType().GetProperty("Phase")?.GetValue(session));
            sb.Append(", scene ").Append(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
            sb.Append(", clients [").Append(string.Join(",", m.ConnectedClientsIds)).Append(']');
            sb.Append(", spawned ").Append(m.SpawnManager.SpawnedObjects.Count);
            sb.Append(", players:");
            foreach (var no in m.SpawnManager.SpawnedObjectsList)
            {
                if (!no.IsPlayerObject) continue;
                // Where the player is: its first NetworkTransform (Bards moves a child body), else the root.
                var t = no.transform;
                var bs = no.ChildBehaviours;
                for (int i = 0; i < bs.Count; i++) if (bs[i] is Unity.Netcode.Components.NetworkTransform nt) { t = nt.transform; break; }
                var p = t.position;
                sb.Append(" #").Append(no.NetworkObjectId).Append(" owner ").Append(no.OwnerClientId)
                  .Append(no.IsOwner ? " (mine)" : " (remote)").Append(" at ").Append(p.x.ToString("F1")).Append(',').Append(p.y.ToString("F1")).Append(',').Append(p.z.ToString("F1")).Append(';');
            }
            if (!listedObjects)
            {
                listedObjects = true;
                sb.Append(" objects:");
                foreach (var no in m.SpawnManager.SpawnedObjectsList) sb.Append(" #").Append(no.NetworkObjectId).Append(' ').Append(no.name).Append(',');
                sb.Append(';');
            }
            var s = m.Stats;
            sb.Append(" msgs: vars ").Append(s.VarsSent).Append('/').Append(s.VarsReceived)
              .Append(" rpcs ").Append(s.RpcsSent).Append('/').Append(s.RpcsReceived)
              .Append(" transforms ").Append(s.TransformsSent).Append('/').Append(s.TransformsReceived)
              .Append(" (sent/received), spawns ").Append(s.Spawns).Append(", despawns ").Append(s.Despawns);
            Log.Info(sb.ToString());
        }
    }
}
