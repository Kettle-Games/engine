using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using ImGuiNET;
using Kettle.Compat;
using Kettle.Compat.Editing;
using Kettle.Editor;
using static SDL.SDL3;

namespace Kettle.Hosting
{
    /// <summary>
    /// The editor's project switcher (G3): File &gt; Open project…, New project… and recent projects, the same in Ctrl K
    /// and as commands (`open-project &lt;folder&gt;`, `new-project &lt;folder&gt;`, `projects`) for every client. A project opens
    /// in its own editor process (its code and assets load from scratch); this one saves its changes and closes.
    /// Recent projects are kept in %LOCALAPPDATA%\Kettle\recent-projects.json.
    /// </summary>
    static class Projects
    {
        const int MaxRecent = 10;
        static readonly ConcurrentQueue<(string folder, bool create)> picked = new ConcurrentQueue<(string, bool)>();
        static bool pickCreate;

        static string RecentFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kettle", "recent-projects.json");

        /// <summary>Recent project folders, newest first (only ones that still have a project file).</summary>
        public static List<string> Recent()
        {
            try
            {
                if (!File.Exists(RecentFile)) return new List<string>();
                var list = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(RecentFile)) ?? new List<string>();
                return list.Where(f => File.Exists(Path.Combine(f, KettleProject.FileName))).ToList();
            }
            catch (Exception e) when (e is IOException || e is JsonException || e is UnauthorizedAccessException) { return new List<string>(); }
        }

        /// <summary>Puts a project at the top of the recent list (every development run does).</summary>
        public static void Remember(KettleProject p)
        {
            if (p == null || p.Shipped) return;
            try
            {
                var list = Recent();
                list.RemoveAll(f => string.Equals(Norm(f), Norm(p.Folder), StringComparison.OrdinalIgnoreCase));
                list.Insert(0, Norm(p.Folder));
                if (list.Count > MaxRecent) list.RemoveRange(MaxRecent, list.Count - MaxRecent);
                Directory.CreateDirectory(Path.GetDirectoryName(RecentFile));
                File.WriteAllText(RecentFile, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Log.Warn("projects: couldn't update the recent list: " + e.Message); }
        }

        public static void Install()
        {
            Commands.Register("open-project", "open-project <folder>", "opens another project in the editor (this one saves and closes)", a => OpenProject(string.Join(" ", a), create: false));
            Commands.Register("new-project", "new-project <folder>", "makes a project in a new or empty folder (kettle new) and opens it", a => OpenProject(string.Join(" ", a), create: true));
            Commands.Register("projects", "projects", "lists the recent projects", _ =>
            {
                var r = Recent();
                return r.Count == 0 ? "no recent projects" : string.Join("\n", r.Select((f, i) => $"{i + 1}. {NameOf(f)} — {f}"));
            });
            EditorApp.HostFileMenu += Menu;
            EditorApp.HostActs += act =>
            {
                if (!CanSwitch) return;
                act("Open project…", "folder", () => Pick(create: false));
                act("New project…", "kettle new", () => EditorApp.Prompt("new-project "));
                foreach (var f in Recent())
                {
                    if (IsCurrent(f)) continue;
                    var folder = f;
                    act("Open project " + NameOf(folder), Shorten(folder), () => Say(OpenProject(folder, create: false)));
                }
            };
            PlayerLoop.EarlyUpdate += Poll;
        }

        static bool CanSwitch => KettleHost.Project != null && !KettleHost.Project.Shipped;

        // the recent list, read again only when the menu opens (not every frame it's open)
        static List<string> recentOthers; static bool recentWasOpen;
        static List<string> RecentOthers()
        {
            bool open = EditorMenu.IsShowing("main");
            if (recentOthers == null || (open && !recentWasOpen)) recentOthers = Recent().Where(f => !IsCurrent(f)).ToList();
            recentWasOpen = open;
            return recentOthers;
        }

        static void Menu()
        {
            if (!CanSwitch) return;
            if (EditorMenu.Item("Open project…")) Pick(create: false);
            if (EditorMenu.Item("New project…")) Pick(create: true);
            var recent = RecentOthers();
            if (EditorMenu.BeginMenu("Recent projects", recent.Count > 0))
            {
                foreach (var f in recent)
                {
                    if (EditorMenu.Item(NameOf(f))) Say(OpenProject(f, create: false));
                    if (EditorMenu.LastItemHovered) EditorMenu.Tip(f);
                }
                EditorMenu.EndMenu();
            }
        }

        // ---------------------------------------------------------------- the system's folder picker

        static unsafe void Pick(bool create)
        {
            pickCreate = create;
            string start = Path.GetDirectoryName(KettleHost.Project?.Folder ?? Environment.CurrentDirectory);
            var startBytes = System.Text.Encoding.UTF8.GetBytes((start ?? "") + "\0");
            fixed (byte* s = startBytes) SDL_ShowOpenFolderDialog(&OnPicked, IntPtr.Zero, null, s, false);
            EditorApp.Status(create ? "Choose an empty folder for the new project" : "Choose a project folder");
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
        static unsafe void OnPicked(IntPtr userdata, byte** files, int filter)
        {
            // may run on another thread: hand the folder to the main loop
            if (files == null || files[0] == null) return;
            var folder = Marshal.PtrToStringUTF8((IntPtr)files[0]);
            if (!string.IsNullOrEmpty(folder)) picked.Enqueue((folder, pickCreate));
        }

        static void Poll()
        {
            while (picked.TryDequeue(out var p)) Say(OpenProject(p.folder, p.create));
        }

        static void Say(string answer)
        {
            if (string.IsNullOrEmpty(answer)) return;
            if (answer.StartsWith(Commands.No, StringComparison.Ordinal)) EditorApp.Status(answer.Substring(Commands.No.Length));
            else EditorApp.Notify(answer);
        }

        // ---------------------------------------------------------------- switching

        static string OpenProject(string folder, bool create)
        {
            if (!CanSwitch) return Commands.No + "projects are opened from a development run (kettle edit)";
            folder = (folder ?? "").Trim().Trim('"');
            if (folder.Length == 0) return Commands.No + (create ? "new-project needs a folder" : "open-project needs a folder");
            // a recent project by name works too
            if (!create && !Directory.Exists(folder))
            {
                var byName = Recent().FirstOrDefault(f => string.Equals(NameOf(f), folder, StringComparison.OrdinalIgnoreCase));
                if (byName != null) folder = byName;
            }
            folder = Path.GetFullPath(folder);
            if (create)
            {
                if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) return Commands.No + $"{folder} isn't empty: a new project needs a new or empty folder";
            }
            else
            {
                if (!File.Exists(Path.Combine(folder, KettleProject.FileName))) return Commands.No + $"no {KettleProject.FileName} in {folder}";
                if (IsCurrent(folder)) return Commands.No + "that project is already open";
            }

            // the new editor gets this one's way of running (a headless editor is a check: so is the next one)
            var opt = KettleHost.Options;
            var pass = new List<string>();
            if (opt != null && opt.Headless)
            {
                pass.Add("--headless");
                pass.Add("--frames"); pass.Add("120");
                if (opt.Extra.TryGetValue("log-dir", out var ld) && ld != "true") { pass.Add("--log-dir"); pass.Add(Path.Combine(ld, "next")); }
                pass.Add("--no-hot-reload");
            }
            string verb = create ? "new" : "edit";
            var args = new List<string> { verb, folder };
            if (create && opt != null && opt.Headless) args.Add("--no-open");
            args.AddRange(pass);
            // headless (a check), new-project only makes the project: wait for it, so "made" is true when it's said
            bool makeOnly = create && opt != null && opt.Headless;
            if (!Launch(args, makeOnly, out var error)) return Commands.No + (makeOnly ? "kettle new failed: " : "couldn't start the editor: ") + error;

            // this editor saves its changes and closes
            var saved = EditCommands.DirtyCount > 0 ? EditCommands.SaveAll().Count : 0;
            EditCommands.Note(create ? "new project" : "project opened", $"{NameOf(folder)} ({folder}){(saved > 0 ? $"; {saved} file(s) saved here first" : "")}");
            Log.Info($"projects: {(create ? "making" : "opening")} {folder} in a new editor; this one closes{(saved > 0 ? $" ({saved} file(s) saved)" : "")}");
            if (makeOnly) return $"made {NameOf(folder)}";
            UnityEngine.Application.Quit();
            return (create ? "making and opening " : "opening ") + NameOf(folder);
        }

        static bool Launch(List<string> args, bool wait, out string error)
        {
            error = null;
            string engine = KettleHost.EngineRoot;
            string kettle = engine != null ? Path.Combine(engine, "hosts", "Kettle", "bin", "Debug", "net10.0", "win-x64", "kettle.exe") : null;
            // the running program when it is kettle itself, else the checkout's kettle, else dotnet run
            string self = Environment.ProcessPath;
            string exe = self != null && Path.GetFileNameWithoutExtension(self).Equals("kettle", StringComparison.OrdinalIgnoreCase) ? self
                : kettle != null && File.Exists(kettle) ? kettle : null;
            string Quote(string a) => a.Contains(' ') ? "\"" + a + "\"" : a;
            var psi = exe != null
                ? new ProcessStartInfo(exe, string.Join(" ", args.Select(Quote)))
                : engine != null ? new ProcessStartInfo("dotnet", $"run --project \"{Path.Combine(engine, "hosts", "Kettle")}\" -- " + string.Join(" ", args.Select(Quote))) : null;
            if (psi == null) { error = "no kettle program found (run from the Kettle checkout)"; return false; }
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = engine ?? Environment.CurrentDirectory;
            try
            {
                using var p = Process.Start(psi);
                if (!wait || p == null) return true;
                if (!p.WaitForExit(120_000)) { error = "it took over two minutes"; return false; }
                if (p.ExitCode != 0) { error = $"exit code {p.ExitCode}"; return false; }
                return true;
            }
            catch (Exception e) { error = e.Message; return false; }
        }

        static bool IsCurrent(string folder) => KettleHost.Project != null && string.Equals(Norm(folder), Norm(KettleHost.Project.Folder), StringComparison.OrdinalIgnoreCase);

        static string NameOf(string folder)
        {
            try { return KettleProject.Load(folder).Name; } catch (Exception) { return Path.GetFileName(Norm(folder)); }
        }

        static string Shorten(string folder)
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var f = Norm(folder);
            return f.StartsWith(Norm(home), StringComparison.OrdinalIgnoreCase) ? "~" + f.Substring(Norm(home).Length) : f;
        }

        static string Norm(string p) => Path.GetFullPath(p).Replace('\\', '/').TrimEnd('/');
    }
}
