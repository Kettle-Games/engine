using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using Kettle.Compat;
using Kettle.Render;

namespace Kettle.Hosting
{
    /// <summary>
    /// Runs a Kettle project in this process: the game's assembly and the project's plug-ins loaded (already beside the
    /// program, or built into a folder given), the engine started on the project's assets, the editor installed unless
    /// this is a shipped build that wasn't asked for it, then the frame loop. One host for every game: the `kettle`
    /// executable, shipped builds and the thin development hosts all end here.
    /// </summary>
    public static class KettleHost
    {
        /// <summary>The project being run.</summary>
        public static KettleProject Project { get; private set; }
        /// <summary>The engine options of this run.</summary>
        public static EngineOptions Options { get; private set; }
        /// <summary>The folder with Kettle.sln above the program (a development checkout), or null (a shipped build).</summary>
        public static string EngineRoot { get; private set; }

        static readonly List<string> probe = new List<string>();
        static bool resolving;

        /// <summary>Runs <paramref name="project"/>. <paramref name="assemblyDir"/>: where the game and plug-in assemblies
        /// were built, when they aren't beside the program.</summary>
        public static int Run(KettleProject project, string[] args, string assemblyDir = null)
        {
            Project = project;
            Kettle.World.WorldSettings.Current = project.World;
            var opt = EngineOptions.Parse(args);
            Options = opt;
            EngineRoot = project.Shipped ? null : FindEngineRoot();
            // relative paths in checks (shots, edit scripts, replays) are from the engine root in a checkout, else from
            // the program's folder
            Directory.SetCurrentDirectory(EngineRoot ?? AppContext.BaseDirectory);
            string logs = opt.Extra.TryGetValue("log-dir", out var logDir) && logDir != "true" ? logDir : DefaultLogFolder(project);
            Log.Open(logs);
            Log.Info($"Kettle — {project.Name} {project.Version} from {project.ContentRoot}{(project.Shipped ? " (shipped build)" : "")}");
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Crash(logs, e.ExceptionObject as Exception);
            if (opt.Project != null && project.UnityCompatible) project.UnityRoot = opt.Project.Replace('\\', '/');   // --project: another copy of the Unity folder
            if (assemblyDir != null) probe.Add(assemblyDir);
            probe.Add(AppContext.BaseDirectory);
            if (!resolving) { resolving = true; AssemblyLoadContext.Default.Resolving += Resolve; }

            // a shipped build has no edit layer, no file watching and no editor unless asked (--editor, --edits dir)
            bool editor = !project.Shipped || opt.EditorOpen || opt.Extra.ContainsKey("editor");
            if (project.Shipped)
            {
                if (!opt.Extra.ContainsKey("edits")) opt.Extra["edits"] = "none";
                if (!opt.Extra.ContainsKey("shader-cache")) opt.Extra["shader-cache"] = Path.Combine(AppContext.BaseDirectory, "ShaderCache");
                if (!editor) opt.Extra["no-watch"] = "true";
            }
            else if (project.Edits != null && !opt.Extra.ContainsKey("edits")) opt.Extra["edits"] = project.Edits;

            // --record-assets file: every asset file opened, written there at the end (a build packs what a game uses)
            opt.Extra.TryGetValue("record-assets", out var recordTo);
            if (recordTo != null) AssetFiles.Record();
            AllocTypes.StartIfAsked();
            try
            {
                var game = project.Game != null ? Load(project.Game.Assembly) : null;
                if (game != null && !project.Shipped) UseNatives(project, game, opt);
                var plugins = new List<IKettlePlugin>();
                foreach (var pr in project.Plugins)
                {
                    var asm = Load(pr.Assembly);
                    foreach (var t in asm.GetExportedTypes())
                        if (typeof(IKettlePlugin).IsAssignableFrom(t) && !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) != null)
                            plugins.Add((IKettlePlugin)Activator.CreateInstance(t));
                }

                Kettle.Input.InputHub.ConfigureSdl();   // HIDAPI pads, Joy-Con pairing: before SDL_Init
                bool xr = opt.Extra.ContainsKey("xr") || opt.Extra.ContainsKey("xr-mock");
                if (opt.Extra.ContainsKey("xr-mock")) Kettle.XrMock.MockRuntime.Install();   // a headset-less OpenXR runtime for checks
                using var gpu = new GpuDevice(opt.Headless, opt.Width, opt.Height, project.Setting("title", project.Name) + (project.Shipped ? "" : " — Kettle"), xr);
                Boot.Init(opt, project.ContentRoot, game);
                if (project.Scenes.Count > 0) { UnityEngine.SceneManagement.SceneManager.BuildScenes.Clear(); UnityEngine.SceneManagement.SceneManager.BuildScenes.AddRange(project.Scenes); }
                HostSystems.Init(gpu, opt);
                AreaWiring.Init(args);
                ProjectDefaults.Apply(project, opt);
                ProjectDefaults.BeforeEditor(project, opt);
                if (editor) { Kettle.Editor.EditorApp.Install(opt); HostCommands.Install(); Projects.Install(); }
                if (!project.Shipped && !opt.Headless) Projects.Remember(project);   // checks don't fill the recent list
                foreach (var p in plugins)
                {
                    try { p.Install(opt, project); Log.Info("plug-in: " + p.GetType().FullName); }
                    catch (Exception e) { Log.Exception(e, "plug-in " + p.GetType().FullName); }
                }
                Boot.StartGame(SessionSnapshot.Install(opt) ?? opt.Scene ?? project.StartScene);
                Loop(gpu, opt);
                HostSystems.Shutdown();
                if (recordTo != null)
                {
                    var files = AssetFiles.Recorded();
                    files.Sort(StringComparer.OrdinalIgnoreCase);
                    File.WriteAllLines(recordTo, files);
                    Log.Info($"recorded {files.Count} asset files into {recordTo}");
                }
            }
            catch (Exception e)
            {
                Log.Exception(e, "fatal");
                Crash(logs, e);
                return 1;
            }
            return 0;
        }

        static void Loop(GpuDevice gpu, EngineOptions opt)
        {
            var clock = Stopwatch.StartNew();
            double last = clock.Elapsed.TotalSeconds;
            int frames = opt.Frames < 0 ? int.MaxValue : opt.Frames;
            for (int frame = 0; frame < frames && !Engine.QuitRequested; frame++)
            {
                HostSystems.PumpEvents(gpu);
                double now = clock.Elapsed.TotalSeconds;
                float dt = opt.FixedDeltaTime > 0 ? opt.FixedDeltaTime : (float)(now - last);
                last = now;
                string shot = null;
                for (int s = 0; s < opt.Shots.Count; s++) if (opt.ShotFrame(s) == frame) shot = opt.Shots[s].path;
                HostSystems.Frame(gpu, dt, shot);
                if (gpu.Xr != null && gpu.Xr.ExitRequested) Engine.RequestQuit();
                if (frame % 600 == 0 && frame > 0) Log.Info($"frame {frame}, {UnityEngine.Time.time:F1}s");
            }
            UnityEngine.Application.RaiseQuittingInternal();
        }

        /// <summary>Development runs: the project's native libraries are loaded from where they are (a shipped build has them
        /// beside the program). Steam only with --steam (and then the app id from the project's settings, the way a
        /// steam_appid.txt would give it), so runs and checks don't sign into the Steam client.</summary>
        static void UseNatives(KettleProject project, Assembly game, EngineOptions opt)
        {
            bool steam = opt.Extra.ContainsKey("steam");
            var natives = project.ResolveNatives();
            if (steam && project.Setting("steamAppId") is string app) Environment.SetEnvironmentVariable("SteamAppId", app);
            if (natives.Count == 0) return;
            System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(game, (name, asm, search) =>
            {
                if (!steam && name.StartsWith("steam_api", StringComparison.OrdinalIgnoreCase)) return IntPtr.Zero;
                foreach (var n in natives)
                    if (string.Equals(Path.GetFileNameWithoutExtension(n), name, StringComparison.OrdinalIgnoreCase) || string.Equals(Path.GetFileName(n), name, StringComparison.OrdinalIgnoreCase))
                        return System.Runtime.InteropServices.NativeLibrary.Load(n);
                return IntPtr.Zero;
            });
            Log.Info($"natives: {natives.Count} from the project{(steam ? $", Steam on (app {project.Setting("steamAppId")})" : ", Steam off (--steam turns it on)")}");
        }

        /// <summary>An assembly by name: beside the program, else in the build folder.</summary>
        public static Assembly Load(string name)
        {
            try { return Assembly.Load(new AssemblyName(name)); }
            catch (FileNotFoundException) { throw new FileNotFoundException($"the assembly {name} wasn't found beside the program or in {string.Join(", ", probe)}"); }
        }

        static Assembly Resolve(AssemblyLoadContext ctx, AssemblyName name)
        {
            foreach (var dir in probe)
            {
                var f = Path.Combine(dir, name.Name + ".dll");
                if (File.Exists(f)) return ctx.LoadFromAssemblyPath(Path.GetFullPath(f));
            }
            return null;
        }

        /// <summary>Logs: the checkout's logs folder in development, else the player's AppData (…/Local/&lt;game&gt;/logs).</summary>
        static string DefaultLogFolder(KettleProject p)
        {
            if (!p.Shipped && EngineRoot != null) return Path.Combine(EngineRoot, "logs");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Safe(p.Name), "logs");
        }

        static string Safe(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s;
        }

        /// <summary>A crash file beside the log: what happened and where, for the player to send.</summary>
        static void Crash(string folder, Exception e)
        {
            if (e == null) return;
            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.txt"),
                    $"{Project?.Name} {Project?.Version}\n{Environment.OSVersion} · .NET {Environment.Version}\n\n{e}\n");
            }
            catch { }
        }

        public static string FindEngineRoot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Kettle.sln"))) d = d.Parent;
            return d?.FullName;
        }
    }
}
