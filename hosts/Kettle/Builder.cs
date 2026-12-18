using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Kettle.Hosting;

namespace Kettle.Cli
{
    /// <summary>
    /// `kettle build`: a standalone Windows build players run without .NET, the project or the engine's source.
    ///  1. the engine (this program) published self-contained for win-x64, ReadyToRun;
    ///  2. the game's code and plug-ins built in Release (no DEVELOPMENT_BUILD) and put beside it;
    ///  3. the assets packed under Content: a Unity-compatible project's Assets, ProjectSettings and Packages (no source
    ///     code), plus, from Unity's package cache, the script ids (.meta) and the files a run of each scene opened;
    ///  4. kettle.project.json for the shipped layout, the program renamed after the game, version.txt;
    ///  5. the shaders compiled ahead of time into ShaderCache by running each scene once;
    ///  6. unless --no-check: the build copied to a fresh temporary folder and run there with the project's and the
    ///     engine's folders blocked (KETTLE_BLOCKED_PATHS) and no .NET on the path, a screenshot of each scene.
    /// </summary>
    public static class Builder
    {
        public static string OutputFolder(KettleProject p, bool release) => Path.Combine(p.Folder, ".kettle", "bin", release ? "Release" : "Debug");

        /// <summary>Builds the project's game and plug-in assemblies into one folder; returns it.</summary>
        public static string BuildCode(KettleProject p, bool release)
        {
            var outDir = OutputFolder(p, release);
            var projects = new List<string>();
            if (p.Game?.Project != null) projects.Add(p.Resolve(p.Game.Project));
            foreach (var x in p.Plugins) if (x.Project != null) projects.Add(p.Resolve(x.Project));
            if (p.Scripts.Count > 0) projects.Add(ScriptProject.Write(p));
            foreach (var proj in projects.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var props = (p.UnityRoot != null ? $" -p:KettleUnityRoot=\"{p.UnityRoot}\"" : "") + (release ? " -p:KettleRelease=true" : "");
                Say($"building {Path.GetFileName(proj)} ({(release ? "Release" : "Debug")})");
                Dotnet($"build \"{proj}\" -c {(release ? "Release" : "Debug")} -o \"{outDir}\" -p:CopyLocalLockFileAssemblies=true -nologo -v:q -clp:ErrorsOnly{props}");
            }
            return outDir;
        }

        public static int Build(string folder, string[] args)
        {
            var sw = Stopwatch.StartNew();
            var p = KettleProject.Load(folder);
            string engine = KettleHost.FindEngineRoot() ?? throw new BuildFailed("kettle build runs from the Kettle source checkout (it publishes the engine)");
            string version = Arg(args, "--version") ?? p.Version;
            if (Arg(args, "--version-file") is string vf) version = File.ReadAllText(Path.GetFullPath(vf)).Trim();
            string name = Safe(p.Name);
            string output = Path.GetFullPath(Arg(args, "--out") ?? Path.Combine(p.Folder, "builds", $"{name}-{version}-win-x64"));
            bool check = !args.Contains("--no-check");
            var scenes = p.Scenes.Count > 0 ? p.Scenes : (p.StartScene != null ? new List<string> { p.StartScene } : new List<string>());
            if (scenes.Count == 0) throw new BuildFailed("the project names no scenes (\"scenes\" or \"startScene\")");

            // only a folder we made before is replaced
            if (Directory.Exists(output))
            {
                if (!File.Exists(Path.Combine(output, ".kettle-build")) && Directory.EnumerateFileSystemEntries(output).Any())
                    throw new BuildFailed($"{output} exists and isn't a Kettle build: choose another --out");
                Directory.Delete(output, true);
            }
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, ".kettle-build"), $"{p.Name} {version} {DateTime.Now:yyyy-MM-dd HH:mm}\n");
            var work = Path.Combine(p.Folder, ".kettle", "build-work");
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Directory.CreateDirectory(work);

            // 1. the engine, self-contained
            Say("publishing the engine (self-contained win-x64, ReadyToRun)");
            var cli = Path.Combine(engine, "hosts", "Kettle", "Kettle.Cli.csproj");
            bool r2r = !args.Contains("--no-r2r");
            try { Dotnet($"publish \"{cli}\" -c Release -r win-x64 --self-contained true -o \"{output}\" -p:PublishReadyToRun={(r2r ? "true" : "false")} -p:DebugType=none -nologo -v:q -clp:ErrorsOnly"); }
            catch (BuildFailed) when (r2r)
            {
                Say("ReadyToRun failed; publishing without it");
                Dotnet($"publish \"{cli}\" -c Release -r win-x64 --self-contained true -o \"{output}\" -p:PublishReadyToRun=false -p:DebugType=none -nologo -v:q -clp:ErrorsOnly");
            }

            // 2. the game's code
            string bin = BuildCode(p, release: true);
            int copied = 0;
            foreach (var f in Directory.GetFiles(bin, "*.dll"))
            {
                var dest = Path.Combine(output, Path.GetFileName(f));
                if (File.Exists(dest)) continue;   // the engine's own assemblies come from the publish
                File.Copy(f, dest); copied++;
            }
            foreach (var n in p.ResolveNatives()) { File.Copy(n, Path.Combine(output, Path.GetFileName(n)), true); Say("native: " + Path.GetFileName(n)); }
            Say($"game code: {copied} assemblies ({string.Join(", ", (p.Game != null ? new[] { p.Game.Assembly } : new string[0]).Concat(p.Plugins.Select(x => x.Assembly)))})");

            // 3. the assets
            var content = Path.Combine(output, "Content");
            long bytes = 0; int files = 0;
            if (p.UnityCompatible)
            {
                var exe0 = Path.Combine(output, "kettle.exe");
                var recorded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var scene in scenes)
                {
                    var list = Path.Combine(work, "assets-" + Path.GetFileNameWithoutExtension(scene) + ".txt");
                    Say($"tracing what {scene} opens");
                    Run(exe0, $"run \"{p.Folder}\" --code \"{bin}\" --headless --edits none --no-watch --frames 200 --scene \"{scene}\" --record-assets \"{list}\" --log-dir \"{Path.Combine(work, "trace-logs")}\"", null, 900);
                    if (File.Exists(list)) foreach (var l in File.ReadAllLines(list)) recorded.Add(l.Replace('\\', '/'));
                }
                string root = p.UnityRoot.Replace('\\', '/');
                foreach (var top in new[] { "Assets", "ProjectSettings", "Packages" })
                    CopyTree(Path.Combine(root, top), Path.Combine(content, top), ref files, ref bytes);
                // Unity's package cache: every .meta (the ids scripts and assets are known by) and what the runs opened
                var cache = Path.Combine(root, "Library", "PackageCache");
                if (Directory.Exists(cache))
                {
                    foreach (var meta in Directory.EnumerateFiles(cache, "*.meta", SearchOption.AllDirectories))
                        CopyFile(meta, Path.Combine(content, Path.GetRelativePath(root, meta)), ref files, ref bytes);
                    string cacheNorm = cache.Replace('\\', '/') + "/";
                    foreach (var f in recorded)
                        if (f.StartsWith(cacheNorm, StringComparison.OrdinalIgnoreCase) && File.Exists(f))
                            CopyFile(f, Path.Combine(content, Path.GetRelativePath(root, f)), ref files, ref bytes);
                }
                int outside = recorded.Count(f => !f.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase) && !f.Equals(root, StringComparison.OrdinalIgnoreCase) && !f.StartsWith(engine.Replace('\\', '/') + "/", StringComparison.OrdinalIgnoreCase));
                if (outside > 0) Say($"warning: {outside} files opened outside the project and the engine weren't packed (see {work})");
            }
            else
            {
                // a Kettle project: its Assets and the asset index (scripts are compiled in; their ids stay in the index)
                foreach (var top in new[] { "Assets", "Settings" })
                    if (Directory.Exists(Path.Combine(p.Folder, top))) CopyTree(Path.Combine(p.Folder, top), Path.Combine(content, top), ref files, ref bytes);
                var index = Path.Combine(p.Folder, Kettle.Formats.KettleFormat.AssetIndexFileName);
                if (File.Exists(index)) CopyFile(index, Path.Combine(content, Path.GetFileName(index)), ref files, ref bytes);
            }
            Say($"content: {files} files, {bytes / 1048576.0:0} MB");

            // 4. the shipped layout
            var shipped = KettleProject.Load(folder);
            shipped.Version = version;
            if (shipped.UnityCompatible) shipped.UnityRoot = content;
            else shipped.ContentFolder = content;
            shipped.Folder = output.Replace('\\', '/');
            shipped.Scenes = scenes;
            shipped.Save(Path.Combine(output, KettleProject.FileName), shipped: true);
            File.WriteAllText(Path.Combine(output, "version.txt"), version + "\n");
            var exe = Path.Combine(output, name + ".exe");
            File.Move(Path.Combine(output, "kettle.exe"), exe, true);

            // 5. shaders ahead of time
            foreach (var scene in scenes)
            {
                Say($"compiling shaders for {scene}");
                Run(exe, $"--headless --frames 120 --scene \"{scene}\" --log-dir \"{Path.Combine(work, "warm-logs")}\"", null, 900);
            }
            int shaders = Directory.Exists(Path.Combine(output, "ShaderCache")) ? Directory.GetFiles(Path.Combine(output, "ShaderCache"), "*.bin").Length : 0;
            Say($"shader cache: {shaders} variants");
            long total = Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
            Say($"built {output} ({total / 1048576.0:0} MB) in {sw.Elapsed.TotalSeconds:0} s");

            if (!check) return 0;
            return Check.Run(p, output, exe, scenes, engine) ? 0 : 3;
        }

        // ---- helpers ------------------------------------------------------------------

        static void CopyTree(string from, string to, ref int files, ref long bytes)
        {
            if (!Directory.Exists(from)) return;
            foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(from, f).Replace('\\', '/');
                if (Skip(rel)) continue;
                CopyFile(f, Path.Combine(to, rel), ref files, ref bytes);
            }
        }

        /// <summary>Source code, Unity's hidden and "~" folders and editor junk stay out of a build (a script's .meta stays: it's its id).</summary>
        static bool Skip(string rel)
        {
            if (rel.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".asmref", StringComparison.OrdinalIgnoreCase)) return true;
            if (rel.EndsWith(".DS_Store") || rel.EndsWith("Thumbs.db")) return true;
            foreach (var part in rel.Split('/')) if (part.StartsWith(".") || part.EndsWith("~")) return true;
            return false;
        }

        static void CopyFile(string from, string to, ref int files, ref long bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            File.Copy(from, to, true);
            files++; bytes += new FileInfo(to).Length;
        }

        static string Arg(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        public static string Safe(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Replace(' ', '-');
        }

        public static void Say(string s) => Console.WriteLine("kettle: " + s);

        static void Dotnet(string args)
        {
            if (Run("dotnet", args, null, 1800) != 0) throw new BuildFailed("dotnet " + args.Split(' ')[0] + " failed (see above)");
        }

        /// <summary>Runs a program, its output passed through; the exit code (-1 on a time-out, after stopping it).</summary>
        public static int Run(string file, string args, Dictionary<string, string> env, int timeoutSeconds)
        {
            var psi = new ProcessStartInfo(file, args) { UseShellExecute = false };
            if (env != null) foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
            using var proc = Process.Start(psi);
            if (!proc.WaitForExit(timeoutSeconds * 1000)) { try { proc.Kill(true); } catch { } return -1; }
            return proc.ExitCode;
        }
    }
}
