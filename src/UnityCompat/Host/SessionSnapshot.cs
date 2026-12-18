using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Kettle.Compat
{
    /// <summary>
    /// Where you were, for code changes that need a restart (PLAN.md decision 6). Under <c>dotnet watch</c> (or with
    /// <c>--resume</c>) the game writes the active scene and the player's position to <c>logs/session.json</c> every two
    /// seconds; started again by the watcher within two minutes, it loads that scene and puts the player back.
    /// </summary>
    public static class SessionSnapshot
    {
        const string File = "logs/session.json";
        static bool on;
        static float nextWrite;
        static Snap restore;
        static int restoreTries;

        sealed class Snap
        {
            public string scene { get; set; }
            public float[] player { get; set; }      // x, y, z, yaw
            public string written { get; set; }
        }

        /// <summary>Starts snapshots when watched; returns the scene to resume (or null to start as asked).</summary>
        public static string Install(EngineOptions opt)
        {
            on = (Environment.GetEnvironmentVariable("DOTNET_WATCH") == "1" && !opt.Headless) || opt.Extra.ContainsKey("resume");
            if (!on) return null;
            PlayerLoop.EarlyUpdate += Tick;
            Log.Info("session: snapshots on (a restart after a code change comes back here)");
            if (opt.Scene != null) return null;   // asked for a scene: start there
            try
            {
                if (!System.IO.File.Exists(File)) return null;
                var s = JsonSerializer.Deserialize<Snap>(System.IO.File.ReadAllText(File));
                if (s == null || !DateTime.TryParse(s.written, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when)) return null;
                if ((DateTime.UtcNow - when).TotalSeconds > 120 && !opt.Extra.ContainsKey("resume")) return null;
                restore = s;
                Log.Info($"session: resuming {s.scene}");
                return s.scene;
            }
            catch (Exception e) { Log.Warn("session: " + e.Message); return null; }
        }

        static Transform Player()
        {
            foreach (var mb in PlayerLoop.AllScripts)
                if ((object)mb != null && mb && mb.GetType().Name == "PlayerController" && mb.isActiveAndEnabled)
                    // the body the controller moves (its Rigidbody's object), else the controller's own
                    return (mb.GetType().GetProperty("Body")?.GetValue(mb) as Rigidbody) is Rigidbody rb && rb ? rb.transform : mb.transform;
            return null;
        }

        static void Tick()
        {
            // the game puts the player at its spawn as it starts: wait for that, then move them, and again if it moved back
            if (restore != null && Time.frameCount > 45 && Time.frameCount % 15 == 0)
            {
                var p = Player();
                var at = restore.player != null && restore.player.Length >= 4 ? new Vector3(restore.player[0], restore.player[1], restore.player[2]) : (Vector3?)null;
                if (p == null || at == null) { if (++restoreTries > 40 || at == null) restore = null; }
                else if ((p.position - at.Value).sqrMagnitude > 4f)
                {
                    if (restoreTries++ > 6) { Log.Warn("session: the game keeps moving the player back"); restore = null; }
                    else
                    {
                        p.SetPositionAndRotation(at.Value, Quaternion.Euler(0, restore.player[3], 0));
                        var rb = p.GetComponent<Rigidbody>();
                        if (rb) { rb.position = at.Value; rb.linearVelocity = Vector3.zero; }
                        Log.Info($"session: player back at {p.position}");
                    }
                }
                else if (restoreTries > 0) restore = null;   // moved, and it stayed
            }
            if (Time.unscaledTime < nextWrite) return;
            nextWrite = Time.unscaledTime + 2f;
            var pl = Player();
            var snap = new Snap
            {
                scene = SceneManager.GetActiveScene().path,
                player = pl != null ? new[] { pl.position.x, pl.position.y, pl.position.z, pl.eulerAngles.y } : null,
                written = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            };
            if (string.IsNullOrEmpty(snap.scene)) return;
            try { System.IO.File.WriteAllText(File, JsonSerializer.Serialize(snap)); } catch { }
        }
    }
}
