using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using UnityEngine;

namespace Kettle.Compat.Editing
{
    /// <summary>
    /// Background agents' work, as the jobs panel shows it (M12): each job is a small JSON file an agent keeps up to date
    /// in the jobs folder (KETTLE_JOBS, else <c>.jobs</c> in the edit layer):
    /// <c>{"id","title","who","state":"running|waiting|done|failed","progress":0..1,"branch","note","updated",
    /// "landed":["commit …"],"screenshots":["path.png"]}</c>. The folder is read once a second; a job that finishes puts
    /// a line in the change feed.
    /// </summary>
    public static class Jobs
    {
        public sealed class Job
        {
            public string Id, Title, Who, State, Branch, Note, Updated, File;
            public float Progress;
            public string[] Landed = Array.Empty<string>(), Screenshots = Array.Empty<string>();
            public bool Active => State is "running" or "waiting";
        }

        public static string Folder;
        static readonly List<Job> jobs = new List<Job>();
        static readonly Dictionary<string, (DateTime time, string state)> seen = new Dictionary<string, (DateTime, string)>();
        static float nextPoll;
        public static IReadOnlyList<Job> List => jobs;
        public static event Action Changed;

        static bool installed;
        /// <summary>Starts reading the folder once a second (the editor calls it; nothing is read while there's no folder).</summary>
        public static void Install() { if (installed) return; installed = true; PlayerLoop.EarlyUpdate += Poll; }

        public static void Use(string folder) { Install(); Folder = folder; nextPoll = 0; seen.Clear(); jobs.Clear(); Poll(); }

        static string DefaultFolder()
        {
            var env = Environment.GetEnvironmentVariable("KETTLE_JOBS");
            if (!string.IsNullOrEmpty(env)) return env;
            var root = Kettle.Compat.Loading.AssetLoader.Db?.EditRoot;
            return root != null ? Path.Combine(root, ".jobs") : null;
        }

        /// <summary>Reads the folder again if a second has passed (call it from a frame hook; it reads only changed files).</summary>
        public static void Poll()
        {
            if (Time.realtimeSinceStartup < nextPoll) return;
            nextPoll = Time.realtimeSinceStartup + 1f;
            Folder ??= DefaultFolder();
            if (Folder == null || !Directory.Exists(Folder)) return;
            bool changed = false;
            var files = Directory.GetFiles(Folder, "*.json");
            foreach (var f in files)
            {
                var t = File.GetLastWriteTimeUtc(f);
                if (seen.TryGetValue(f, out var s) && s.time == t) continue;
                Job j;
                try { j = Read(f); } catch (Exception e) { Log.Warn($"jobs: {Path.GetFileName(f)}: {e.Message}"); seen[f] = (t, null); continue; }
                int at = jobs.FindIndex(x => x.File == f);
                string oldState = at >= 0 ? jobs[at].State : null;
                if (at >= 0) jobs[at] = j; else jobs.Add(j);
                if (oldState != null && oldState != j.State && (j.State == "done" || j.State == "failed"))
                    using (EditCommands.As(j.Who ?? "agent"))
                        EditCommands.Note($"job {(j.State == "done" ? "landed" : "failed")}: {j.Title}", j.Landed.Length > 0 ? j.Landed[^1] : j.Note);
                seen[f] = (t, j.State);
                changed = true;
            }
            changed |= jobs.RemoveAll(j => Array.IndexOf(files, j.File) < 0) > 0;
            if (changed)
            {
                // running ones first, then the most recently updated
                jobs.Sort((a, b) =>
                {
                    int c = (a.Active ? 0 : 1).CompareTo(b.Active ? 0 : 1);
                    return c != 0 ? c : string.CompareOrdinal(b.Updated ?? "", a.Updated ?? "");
                });
                Changed?.Invoke();
            }
        }

        static Job Read(string f)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(f), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var r = doc.RootElement;
            string S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            string[] A(string k)
            {
                if (!r.TryGetProperty(k, out var v) || v.ValueKind != JsonValueKind.Array) return Array.Empty<string>();
                var l = new List<string>(); foreach (var x in v.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) l.Add(x.GetString());
                return l.ToArray();
            }
            var j = new Job
            {
                File = f, Id = S("id") ?? Path.GetFileNameWithoutExtension(f), Title = S("title") ?? Path.GetFileNameWithoutExtension(f), Who = S("who") ?? "agent",
                State = (S("state") ?? "running").ToLowerInvariant(), Branch = S("branch"), Note = S("note"), Updated = S("updated"),
                Progress = r.TryGetProperty("progress", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetSingle() : -1, Landed = A("landed"),
            };
            var shots = A("screenshots");
            for (int i = 0; i < shots.Length; i++) if (!Path.IsPathRooted(shots[i])) shots[i] = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(f), shots[i]));
            j.Screenshots = shots;
            return j;
        }
    }
}
