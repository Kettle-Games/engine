using System.Diagnostics;
using Kettle;
using Kettle.Pipeline;
using Kettle.Shells.Start;

/// <summary>
/// The start window's host side: the editor opened without a project (no arguments, or a window without
/// <c>--project</c>) opens a small project of its own (in the user's Kettle folder, never saved) with the
/// <see cref="StartShell"/>, hands the shell the system's folder picker, <c>kettle new</c> and <c>kettle try</c>,
/// and once a project is chosen the editor opens it in Studio.
/// </summary>
static class StartWindow
{
    /// <summary>What the start window chose (set as its loop ends).</summary>
    public static string Chosen;

    /// <summary>The chosen project, read and compiled while the start window was still up.</summary>
    static Session.Prepared prepared;

    /// <summary>What <see cref="Prepare"/> made of this project, once; null when it wasn't prepared.</summary>
    public static Session.Prepared Take(string project)
    {
        var p = prepared;
        prepared = null;
        if (p == null || string.Equals(Path.GetFullPath(p.Project.Root), Path.GetFullPath(project), StringComparison.OrdinalIgnoreCase)) return p;
        p.Dispose();
        return null;
    }

    /// <summary>Reads the chosen project and compiles its scripts on a worker (most of a minute for a big one's first
    /// time): the start window stays up, and stays when it can't be opened.</summary>
    public static StartShell.Opening Prepare(string folder)
    {
        var job = new StartShell.Opening { Name = Path.GetFileName(folder.TrimEnd('/', '\\')) };
        try { job.Name = Kettle.Project.Load(folder).Name ?? job.Name; }
        catch (Exception e) when (e is not OutOfMemoryException) { Failed(e); return job; }
        void Failed(Exception e)
        {
            Log.Error($"opening {folder}: {e.Message}");
            job.Failed = true;
            job.Done = true;
        }
        Task.Run(() =>
        {
            try { prepared = Session.Prepare(folder, brokenScripts: true); job.Done = true; }
            catch (Exception e) when (e is not OutOfMemoryException) { Failed(e); }
        });
        return job;
    }

    /// <summary>The start window's own project: an empty scene for it to stand on, made the first time.</summary>
    public static string Project()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            "Kettle", "start");
        if (!File.Exists(Path.Combine(dir, "kettle.project.json")))
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Cli.New(["new", dir, "--name", "Kettle"]);
        }
        return dir;
    }

    public static bool IsStart(string project)
    {
        string start = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kettle", "start");
        return string.Equals(Path.GetFullPath(project).TrimEnd('/', '\\'), Path.GetFullPath(start).TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What the start shell needs from the system.</summary>
    public static void Connect(StartShell start, Kettle.Platform.GpuDevice device)
    {
        start.ChooseFolder = (from, chosen) => { if (device != null) device.ChooseFolder(from, chosen); else chosen(null); };
        start.MakeProject = Make;
        start.Convert = Convert;
        start.Forget = RecentProjectsFile.Remove;
    }

    /// <summary><c>kettle new</c> in a folder: null, or what went wrong.</summary>
    static string Make(string folder, string name)
    {
        try
        {
            if (File.Exists(Path.Combine(folder, "kettle.project.json"))) return null;   // already one: it opens
            if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) return "That folder isn't empty";
            return Cli.New(["new", folder, "--name", name]) == 0 ? null : "Couldn't make the project";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            Log.Warn($"new project in {folder}: {e.Message}");
            return "Couldn't make the project";
        }
    }

    /// <summary><c>kettle try FOLDER --convert-only</c> in a process of its own (its port too, when one of the engine's
    /// ports names this folder); its output's last line shows as it goes.</summary>
    static StartShell.Conversion Convert(string unity)
    {
        var job = new StartShell.Conversion { Line = "Starting" };
        var args = new List<string> { "try", unity, "--convert-only" };
        if (PortFor(unity) is { } port) { args.Add("--port"); args.Add(port); }
        var psi = Self();
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        Log.Info("start window: kettle " + string.Join(' ', args));
        Process p;
        try { p = Process.Start(psi)!; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn("converting: " + e.Message);
            job.Done = true;
            return job;
        }
        string project = null;
        void Line(string l)
        {
            if (string.IsNullOrWhiteSpace(l)) return;
            if (l.StartsWith("project: ", StringComparison.Ordinal)) project = l["project: ".Length..].Trim();
            job.Line = l.Trim();
            Log.Info("  try: " + l);
        }
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        p.EnableRaisingEvents = true;
        p.Exited += (_, _) =>
        {
            p.WaitForExit();   // the output read to its end
            job.Project = p.ExitCode == 0 && project != null && File.Exists(Path.Combine(project, "kettle.project.json")) ? project : null;
            job.Done = true;
            p.Dispose();
        };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return job;
    }

    /// <summary>This program again (the built editor, or dotnet with its assembly).</summary>
    static ProcessStartInfo Self()
    {
        string exe = Environment.ProcessPath ?? "dotnet";
        var psi = new ProcessStartInfo(exe);
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(typeof(StartWindow).Assembly.Location);
        return psi;
    }

    /// <summary>The port whose port.json names this Unity project as its source (or whose game has its folder's name),
    /// else null. Ports live in their own repositories: the folders KETTLE_PORTS lists (separated by ;), then any folder
    /// beside the engine's repository with a port.json (C:\Projects\bards-kettle).</summary>
    public static string PortFor(string unity)
    {
        string full = Path.GetFullPath(unity).TrimEnd('/', '\\'), folder = Path.GetFileName(full);
        foreach (var dir in PortFolders())
        {
            try
            {
                var plan = Kettle.Unity.Import.PortPlan.Load(dir);
                if (string.Equals(plan.FindSource()?.TrimEnd('/', '\\'), full, StringComparison.OrdinalIgnoreCase)
                    || plan.Name != null && string.Equals(plan.Name, folder, StringComparison.OrdinalIgnoreCase))
                    return dir;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        }
        return null;
    }

    /// <summary>Every folder holding a port.json that <see cref="PortFor"/> considers, KETTLE_PORTS' first.</summary>
    internal static IEnumerable<string> PortFolders()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in (Environment.GetEnvironmentVariable("KETTLE_PORTS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (File.Exists(Path.Combine(d, "port.json")) && seen.Add(Path.GetFullPath(d))) yield return Path.GetFullPath(d);
        string beside;
        try { beside = Path.GetFullPath(Path.Combine(Builder.EngineRoot(), "..", "..")); }
        catch (InvalidOperationException) { yield break; }   // an installed editor, no engine folder beside it
        string[] dirs;
        try { dirs = Directory.GetDirectories(beside); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var d in dirs.Order(StringComparer.Ordinal))
            if (File.Exists(Path.Combine(d, "port.json")) && seen.Add(d)) yield return d;
    }

    /// <summary>A small picture of the project as it looks (the start window's list shows it): the scene without the
    /// editor's panels, cropped to 16:9, in the project's .kettle folder.</summary>
    public static void TakePicture(Session session)
    {
        if (session.Renderer == null || session.Live.Active == null) return;
        var overlay = session.Renderer.Overlay;
        try
        {
            session.Renderer.Overlay = null;
            var px = session.Renderer.RenderAndRead(session.Live.Active);
            var small = Kettle.UI.Thumbnails.CoverCrop(px, session.Renderer.Width, session.Renderer.Height, 512, 288);
            string path = Kettle.Shells.RecentProjects.PictureOf(session.Project.Root);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Kettle.Platform.GpuDevice.WritePng(path, small, 512, 288);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { Log.Warn("start picture: " + e.Message); }
        finally { session.Renderer.Overlay = overlay; }
    }
}
