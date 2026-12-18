using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Kettle;
using Kettle.Compat;
using Kettle.Render;
using SDL;
using static SDL.SDL3;

// Bards on Kettle: one process, the game always running.
//   dotnet run --project hosts/Bards [-- --headless --frames 300 --shot docs/status/x.png --camera x,y,z,yaw,pitch --scene Assets/Overworld.unity]
namespace Bards.Host
{
    public static unsafe class Program
    {
        public static int Main(string[] args)
        {
            var opt = EngineOptions.Parse(args);
            string engineRoot = FindEngineRoot();
            Directory.SetCurrentDirectory(engineRoot);
            // --log-dir dir: this process logs to dir/latest.log (relative to the engine root), e.g. one folder per
            // networked process so a client that leaves and a new one that joins don't share latest-N.log.
            Log.Open(Path.Combine(engineRoot, opt.Extra.TryGetValue("log-dir", out var logDir) && logDir != "true" ? logDir : "logs"));
            string project = opt.Project ?? Environment.GetEnvironmentVariable("BARDS_ROOT") ?? @"C:\Projects\bards";
            Log.Info($"Kettle — Bards from {project}");
            AllocTypes.StartIfAsked();
            try
            {
                Kettle.Input.InputHub.ConfigureSdl();   // HIDAPI pads, Joy-Con pairing: before SDL_Init
                bool xr = opt.Extra.ContainsKey("xr") || opt.Extra.ContainsKey("xr-mock");
                if (opt.Extra.ContainsKey("xr-mock")) Kettle.XrMock.MockRuntime.Install();   // a headset-less OpenXR runtime for checks
                using var gpu = new GpuDevice(opt.Headless, opt.Width, opt.Height, "Bards — Kettle", xr);
                var game = Assembly.Load("Assembly-CSharp");
                Boot.Init(opt, project, game);
                HostSystems.Init(gpu, opt);
                AreaWiring.Init(args);
                Kettle.Editor.EditorApp.Install(opt);
                WorldRegen.Install(opt);
                PlanEditor.Install(opt);
                FootfallPreview.Install();
                XrQuality.Install();
                Boot.StartGame(SessionSnapshot.Install(opt) ?? opt.Scene);
                Run(gpu, opt);
                HostSystems.Shutdown();
            }
            catch (Exception e)
            {
                Log.Exception(e, "fatal");
                return 1;
            }
            return 0;
        }

        static void Run(GpuDevice gpu, EngineOptions opt)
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

        static string FindEngineRoot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Kettle.sln"))) d = d.Parent;
            return d?.FullName ?? Directory.GetCurrentDirectory();
        }
    }
}
