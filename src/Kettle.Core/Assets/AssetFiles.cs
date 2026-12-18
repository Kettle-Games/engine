using System;
using System.Collections.Generic;
using System.IO;

namespace Kettle
{
    /// <summary>
    /// Every asset file the engine opens passes here. A build records them (what to pack beyond the project's own assets:
    /// the package files a game really uses), and the clean-folder check refuses them under the folders in
    /// KETTLE_BLOCKED_PATHS (';'-separated), so a build that still reaches into its source fails loudly instead of
    /// quietly working on the build machine.
    /// </summary>
    public static class AssetFiles
    {
        static readonly string[] blocked = Split(Environment.GetEnvironmentVariable("KETTLE_BLOCKED_PATHS"));
        static HashSet<string> recorded;
        static readonly object gate = new object();

        /// <summary>Starts recording the files opened.</summary>
        public static void Record() { lock (gate) recorded ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase); }

        /// <summary>What was opened since <see cref="Record"/>, as full paths.</summary>
        public static List<string> Recorded() { lock (gate) return recorded != null ? new List<string>(recorded) : new List<string>(); }

        /// <summary>Checks and records a path about to be opened; returns it.</summary>
        public static string Use(string path)
        {
            if (path == null) return null;
            if (blocked.Length > 0)
            {
                var full = Norm(Path.GetFullPath(path));
                foreach (var b in blocked)
                    if (full.Equals(b, StringComparison.OrdinalIgnoreCase) || full.StartsWith(b + "/", StringComparison.OrdinalIgnoreCase))
                    {
                        Log.Error($"blocked: {path} is under {b} (KETTLE_BLOCKED_PATHS)");
                        throw new UnauthorizedAccessException($"{path} is under a blocked folder ({b})");
                    }
            }
            if (recorded != null) lock (gate) recorded.Add(Norm(Path.GetFullPath(path)));
            return path;
        }

        static string[] Split(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return Array.Empty<string>();
            var list = new List<string>();
            foreach (var p in s.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) list.Add(Norm(Path.GetFullPath(p)));
            return list.ToArray();
        }

        static string Norm(string p) => p.Replace('\\', '/').TrimEnd('/');
    }
}
