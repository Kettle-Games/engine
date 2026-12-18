using System;
using Kettle.Compat.Editing;
using UnityEngine;
using Object = UnityEngine.Object;
using Vector4 = System.Numerics.Vector4;

namespace Kettle.Editor
{
    // One activity feed for every change, whatever made it: the mouse and keys, the command bar, an agent (or the
    // inbox), a script, a file changed on disk (an asset or plan edited outside, a hot reload, a git pull), a networked
    // peer. It is EditCommands.Feed; this is how the editor shows it: each new entry as a short toast at rest (the
    // source's colour), its target briefly outlined in the world in that colour, whoever made it, and the Activity
    // panel (History.cs) with the full list, filters by source, revert, and a click that selects and frames the target.
    // Agents have no path of their own: they run the same commands and show in the same feed.
    public static partial class EditorApp
    {
        public enum ActivitySource { You, CommandBar, Agents, Scripts, Files, Peers, Engine }
        public static readonly string[] ActivitySourceNames = { "You", "Command bar", "Agents", "Scripts", "Files", "Peers", "Engine" };

        /// <summary>Which kind of source a feed entry's "who" is.</summary>
        public static ActivitySource SourceOf(string who)
        {
            if (string.IsNullOrEmpty(who)) return ActivitySource.Engine;
            switch (who)
            {
                case "mouse": case "vr": case "keys": return ActivitySource.You;
                case "typed": return ActivitySource.CommandBar;
                case "script": return ActivitySource.Scripts;
                case "disk": case "git": case "hot reload": return ActivitySource.Files;
            }
            if (who.StartsWith("agent", StringComparison.Ordinal) || who.StartsWith("inbox", StringComparison.Ordinal)) return ActivitySource.Agents;
            if (who.StartsWith("peer", StringComparison.Ordinal)) return ActivitySource.Peers;
            return ActivitySource.Engine;
        }

        /// <summary>A source's colour: you in the text colour, the command bar copper, agents blue, files amber, peers
        /// live green, scripts dim, the engine (safe edits rolling back) red.</summary>
        static Vector4 WhoColor(string who) => SourceOf(who) switch
        {
            ActivitySource.You => Theme.Current.Text,
            ActivitySource.CommandBar => Theme.Current.Accent,
            ActivitySource.Agents => Theme.Current.Agent,
            ActivitySource.Files => Theme.Current.Waiting,
            ActivitySource.Peers => Theme.Current.Live,
            ActivitySource.Scripts => Theme.Current.TextDim,
            _ => Theme.Current.Danger,
        };

        static GameObject flashTarget;
        static float flashAt;
        static Vector4 flashColor;
        const float FlashSeconds = 1.6f;
        static bool activityInstalled;
        static int activeJobs;

        static void InstallActivity()
        {
            if (activityInstalled) return;
            activityInstalled = true;
            EditCommands.FeedAdded += OnFeed;
            Kettle.Compat.HotReload.Applied += types => EditCommands.Record("code", "hot reload", $"code reloaded (#{Kettle.Compat.HotReload.Count}, {types.Length} types)");
        }

        static void OnFeed(EditCommands.FeedEntry e)
        {
            // at rest: a brief toast, the source's dot
            if (e.Kind is "undo" or "redo" or "goto" or "edit" or "revert" or "save" or "checkpoint" or "file" or "code" or "peer" or "note")
                Notify(ToastOf(e), WhoColor(e.Who));
            // the target, outlined a moment in the world, whoever changed it
            var go = e.Target is Component c ? (c ? c.gameObject : null) : e.Target as GameObject;
            if (go && go.scene.IsValid())
            {
                flashTarget = go; flashAt = Time.realtimeSinceStartup; flashColor = WhoColor(e.Who);
            }
        }

        static string ToastOf(EditCommands.FeedEntry e)
        {
            string who = SourceOf(e.Who) == ActivitySource.You ? "" : e.Who + " · ";
            string s = who + e.Label + (e.New != null && e.Kind is "edit" or "revert" ? " → " + e.New : "");
            return s.Length > 80 ? s.Substring(0, 78) + "…" : s;
        }

        /// <summary>The flash's strength now (1 → 0 over its time), 0 when there is none.</summary>
        static float FlashAlpha => flashTarget ? Mathf.Clamp01(1f - (Time.realtimeSinceStartup - flashAt) / FlashSeconds) : 0f;

        /// <summary>Each Edit frame: a job starting brings its panel up (once; closing it keeps it closed until the next).</summary>
        static void UpdateActivity()
        {
            if (flashTarget && FlashAlpha <= 0) flashTarget = null;
            int active = 0;
            var jobs = Jobs.List;
            for (int i = 0; i < jobs.Count; i++) if (jobs[i].Active) active++;
            if (active > activeJobs && !showJobs && Offers("Jobs")) { showJobs = true; Log.Info("editor: a job started, showing Jobs"); }
            activeJobs = active;
        }
    }
}
