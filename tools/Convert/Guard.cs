using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace Kettle.Convert
{
    /// <summary>
    /// Keeps the converter's writes away from projects it must never touch. Every write and delete goes through
    /// <see cref="CheckWrite"/>, which resolves junctions/symlinks on the whole path first, so a link inside a copy
    /// can't lead back into a protected folder.
    /// </summary>
    static class Guard
    {
        /// <summary>Folders the converter never writes into or deletes from, whatever the flags.</summary>
        public static readonly List<string> ProtectedRoots = Roots();

        // KETTLE_CONVERT_PROTECT adds more (';'-separated): for protecting other Unity projects, and for testing the guard
        static List<string> Roots()
        {
            var l = new List<string> { @"C:\Projects\bards" };
            if (Environment.GetEnvironmentVariable("KETTLE_BARDS") is string kb && kb.Length > 0) l.Add(kb);
            string extra = Environment.GetEnvironmentVariable("KETTLE_CONVERT_PROTECT");
            if (!string.IsNullOrEmpty(extra))
                foreach (var p in extra.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) l.Add(Path.GetFullPath(p));
            return l;
        }

        /// <summary>The path with every link on the way resolved (for paths that don't exist yet: their existing ancestor resolved).</summary>
        public static string Physical(string path)
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetPathRoot(full);
            string cur = root;
            var parts = full.Substring(root.Length).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string next = Path.Combine(cur, parts[i]);
                FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : File.Exists(next) ? new FileInfo(next) : null;
                if (info != null && info.LinkTarget != null)
                {
                    var target = info.ResolveLinkTarget(true);
                    if (target != null) next = Physical(target.FullName);
                }
                cur = next;
            }
            return cur.TrimEnd('\\', '/');
        }

        public static bool IsInside(string path, string root)
        {
            path = path.TrimEnd('\\', '/');
            root = root.TrimEnd('\\', '/');
            return path.Equals(root, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        public static string ProtectedRootOf(string physicalPath)
        {
            foreach (var p in ProtectedRoots)
            {
                string pp = Directory.Exists(p) ? Physical(p) : Path.GetFullPath(p).TrimEnd('\\', '/');
                if (IsInside(physicalPath, pp) || IsInside(physicalPath, Path.GetFullPath(p).TrimEnd('\\', '/'))) return p;
            }
            return null;
        }

        /// <summary>Throws unless <paramref name="path"/> (links resolved) is inside <paramref name="allowedRoot"/> and outside every protected root.</summary>
        public static void CheckWrite(string path, string allowedRoot)
        {
            string phys = Physical(path);
            string prot = ProtectedRootOf(phys);
            if (prot != null) throw new UnauthorizedAccessException($"refusing to write {path}: it is inside the protected folder {prot}");
            if (allowedRoot != null && !IsInside(phys, Physical(allowedRoot)))
                throw new UnauthorizedAccessException($"refusing to write {path}: it resolves to {phys}, outside {allowedRoot}");
        }

        /// <summary>Why <paramref name="root"/> may not be converted in place (null if it may).</summary>
        public static string CheckApplyTarget(string root, bool force)
        {
            string phys = Physical(root);
            string prot = ProtectedRootOf(phys);
            if (prot != null) return $"{root} is (inside) the protected project {prot}: the converter never writes there. Copy the project elsewhere first.";

            string top = Git(root, "rev-parse --show-toplevel");
            if (!string.IsNullOrWhiteSpace(top))
            {
                string topPhys = Physical(top.Trim());
                if (ProtectedRootOf(topPhys) != null) return $"{root} is inside the git work tree {top.Trim()}, a protected project.";
                var protectedRemotes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in ProtectedRoots)
                    foreach (var u in RemoteUrls(p)) protectedRemotes.Add(u);
                foreach (var url in RemoteUrls(root))
                {
                    string local = url.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ? url.Substring(7) : url;
                    if (LooksLocal(local) && ProtectedRootOf(Physical(local)) != null)
                        return $"{root} is a git clone whose remote is the protected project {local}.";
                    if (protectedRemotes.Contains(url) && !force)
                        return $"{root} is a git clone of the same repository as a protected project ({url}). Use --force if this really is a throw-away copy.";
                }
            }
            if (Directory.Exists(Path.Combine(root, "Library")) && !force)
                return $"{root} has a Library/ folder, so it looks like a live Unity project. Convert a copy without Library/, or use --force.";
            return null;
        }

        static bool LooksLocal(string s) => s.Length > 2 && (s[1] == ':' || s.StartsWith(@"\\") || s.StartsWith("/"));

        static IEnumerable<string> RemoteUrls(string dir)
        {
            string text = Git(dir, "remote -v");
            if (string.IsNullOrEmpty(text)) yield break;
            foreach (var line in text.Split('\n'))
            {
                var parts = line.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2) yield return parts[1].Trim();
            }
        }

        static string Git(string dir, string args)
        {
            if (!Directory.Exists(dir)) return null;
            try
            {
                var psi = new ProcessStartInfo("git", $"-C \"{dir}\" {args}")
                {
                    RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                };
                using var p = Process.Start(psi);
                string o = p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                p.WaitForExit(10000);
                return p.ExitCode == 0 ? o : null;
            }
            catch (Exception) { return null; }
        }
    }
}
