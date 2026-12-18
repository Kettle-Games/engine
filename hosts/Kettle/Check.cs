using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kettle.Hosting;

namespace Kettle.Cli
{
    /// <summary>
    /// The clean-folder check after a build: the build copied to a fresh folder and each of its scenes run there, headless,
    /// with the project's and the engine's folders blocked (KETTLE_BLOCKED_PATHS: any asset opened there fails) and no
    /// .NET on the path. Passes when every run exits cleanly, logs no exception and nothing blocked, and leaves its
    /// screenshot (copied to builds/check).
    /// </summary>
    public static class Check
    {
        public static bool Run(KettleProject p, string output, string exe, List<string> scenes, string engine)
        {
            string name = Path.GetFileName(exe);
            string baseDir = Environment.GetEnvironmentVariable("KETTLE_CHECK_DIR") is string d && d.Length > 0 ? d : Path.Combine(Path.GetTempPath(), "kettle-check");
            string dir = Path.Combine(baseDir, Path.GetFileNameWithoutExtension(name) + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Builder.Say($"check: the build into a fresh folder, {dir}");
            CopyAll(output, dir);
            var shots = Path.Combine(p.Folder, "builds", "check");
            Directory.CreateDirectory(shots);

            var blocked = new List<string>();
            if (p.UnityRoot != null) blocked.Add(p.UnityRoot);
            blocked.Add(p.Folder);
            blocked.Add(engine);
            var path = string.Join(";", (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Where(x => x.IndexOf("dotnet", StringComparison.OrdinalIgnoreCase) < 0));
            var env = new Dictionary<string, string>
            {
                ["KETTLE_BLOCKED_PATHS"] = string.Join(";", blocked),
                ["DOTNET_ROOT"] = Path.Combine(dir, "no-dotnet"),
                ["PATH"] = path,
            };
            Builder.Say("check: blocked " + string.Join(", ", blocked));

            bool ok = true;
            foreach (var scene in scenes)
            {
                string tag = Path.GetFileNameWithoutExtension(scene).Replace(' ', '-').ToLowerInvariant();
                string logs = Path.Combine(dir, "check-logs", tag), shot = Path.Combine(dir, "check-" + tag + ".png");
                int code = Builder.Run(Path.Combine(dir, name), $"--headless --frames 360 --scene \"{scene}\" --shot \"{shot}\" --log-dir \"{logs}\"", env, 900);
                var log = Path.Combine(logs, "latest.log");
                var lines = File.Exists(log) ? File.ReadAllLines(log) : new string[0];
                int exceptions = lines.Count(l => l.Contains("Exception")), blockedHits = lines.Count(l => l.Contains("blocked:"));
                bool shotOk = File.Exists(shot);
                if (shotOk) File.Copy(shot, Path.Combine(shots, $"{tag}.png"), true);
                bool pass = code == 0 && exceptions == 0 && blockedHits == 0 && shotOk;
                Builder.Say($"check {scene}: exit {code}, {exceptions} exceptions, {blockedHits} blocked reads, screenshot {(shotOk ? "builds/check/" + tag + ".png" : "missing")} → {(pass ? "ok" : "FAILED")}");
                if (!pass) { ok = false; Builder.Say("  log: " + log); }
            }
            if (ok)
            {
                Builder.Say($"BUILD READY: {output} runs from a clean folder");
                try { Directory.Delete(dir, true); } catch { }
            }
            else Builder.Say($"the build didn't pass; the copy stays in {dir}");
            return ok;
        }

        /// <summary>The build's files in a fresh folder: hard links on the same drive (no extra space; the files are the
        /// build's own), copies across drives.</summary>
        static void CopyAll(string from, string to)
        {
            foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var dest = Path.Combine(to, Path.GetRelativePath(from, f));
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                if (!CreateHardLink(dest, f, IntPtr.Zero)) File.Copy(f, dest, true);
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        static extern bool CreateHardLink(string newFile, string existingFile, IntPtr security);
    }
}
