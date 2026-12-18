using System;
using System.Diagnostics;
using System.IO;
using ImGuiNET;
using Kettle.Compat;
using Kettle.Compat.Editing;
using Kettle.Editor;

namespace Kettle.Hosting
{
    /// <summary>The host's own commands in the editor (every client: Ctrl K, agents, the File menu): `build` makes a
    /// standalone build of the open project in the background (kettle build), its progress in logs/build.log and the
    /// result in the activity feed.</summary>
    static class HostCommands
    {
        static Process build;
        static string buildLog, buildOut;
        static volatile bool buildDone;

        public static void Install()
        {
            Commands.Register("build", "build [--no-check] [--version v]", "makes a standalone Windows build of this project (kettle build)", a => StartBuild(a));
            EditorApp.HostFileMenu += () =>
            {
                bool running = build != null;
                if (EditorMenu.Item(running ? "Building…" : "Build", null, false, !running && KettleHost.EngineRoot != null))
                {
                    var answer = Commands.Run("build", "mouse");
                    if (answer.StartsWith(Commands.No)) EditorApp.Status(answer.Substring(Commands.No.Length));
                }
                if (EditorMenu.LastItemHovered) EditorMenu.Tip(KettleHost.EngineRoot == null ? "Builds are made from the Kettle source checkout" : "A folder players run without .NET or the project (kettle build)");
            };
            PlayerLoop.EarlyUpdate += Poll;
        }

        static string StartBuild(string[] args)
        {
            var p = KettleHost.Project;
            if (p == null) return Commands.No + "no project";
            if (p.Shipped || KettleHost.EngineRoot == null) return Commands.No + "builds are made from the Kettle source checkout";
            if (build != null) return Commands.No + "a build is running";
            string engine = KettleHost.EngineRoot;
            string kettle = Path.Combine(engine, "hosts", "Kettle", "bin", "Debug", "net10.0", "win-x64", "kettle.exe");
            string extra = string.Join(" ", args);
            var psi = File.Exists(kettle)
                ? new ProcessStartInfo(kettle, $"build \"{p.Folder}\" {extra}")
                : new ProcessStartInfo("dotnet", $"run --project \"{Path.Combine(engine, "hosts", "Kettle")}\" -- build \"{p.Folder}\" {extra}");
            psi.UseShellExecute = false; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true; psi.CreateNoWindow = true;
            buildLog = Path.Combine(engine, "logs", "build.log");
            Directory.CreateDirectory(Path.GetDirectoryName(buildLog));
            var log = new StreamWriter(buildLog, false) { AutoFlush = true };
            buildOut = null; buildDone = false;
            build = new Process { StartInfo = psi, EnableRaisingEvents = true };
            build.OutputDataReceived += (_, e) => { if (e.Data == null) return; lock (log) log.WriteLine(e.Data); if (e.Data.Contains("BUILD READY") || e.Data.StartsWith("kettle: built ")) buildOut = e.Data; };
            build.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (log) log.WriteLine(e.Data); };
            build.Exited += (_, _) => { buildDone = true; };
            build.Start();
            build.BeginOutputReadLine(); build.BeginErrorReadLine();
            EditCommands.Note("build started", $"{p.Name} {p.Version}: progress in logs/build.log");
            Log.Info($"editor: build of {p.Name} started ({buildLog})");
            return $"building {p.Name} in the background (logs/build.log)";
        }

        static void Poll()
        {
            if (build == null || !buildDone) return;
            int code = build.ExitCode;
            build.Dispose(); build = null;
            string what = code == 0 ? (buildOut ?? "build ready") : $"build failed (exit {code}): see logs/build.log";
            EditCommands.Note(code == 0 ? "build ready" : "build failed", what.Replace("kettle: ", ""));
            EditorApp.Status(code == 0 ? "Build ready" : "Build failed: see logs/build.log");
            Log.Info("editor: " + what);
        }
    }
}
